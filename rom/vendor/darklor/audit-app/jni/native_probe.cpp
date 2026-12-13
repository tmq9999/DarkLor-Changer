#include <jni.h>
#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fstream>
#include <sstream>
#include <string>
#include <utility>
#include <vector>
#include <sys/stat.h>
#include <sys/socket.h>
#include <sys/system_properties.h>
#include <sys/un.h>
#include <sys/utsname.h>
#include <unistd.h>
#include <EGL/egl.h>
#include <GLES2/gl2.h>
#include <vulkan/vulkan.h>
#include <media/NdkMediaDrm.h>

static std::string readFile(const char* p) {
    std::ifstream f(p);
    if (!f.is_open()) return "";
    std::stringstream s;
    s << f.rdbuf();
    return s.str();
}

static bool exists(const char* p) {
    struct stat st{};
    return stat(p, &st) == 0;
}

static bool socketOk() {
    int fd = socket(AF_UNIX, SOCK_STREAM, 0);
    if (fd < 0) return false;
    sockaddr_un a{};
    a.sun_family = AF_UNIX;
    std::strncpy(a.sun_path, "/dev/socket/darklord", sizeof(a.sun_path) - 1);
    bool ok = connect(fd, reinterpret_cast<sockaddr*>(&a), sizeof(a)) == 0;
    close(fd);
    return ok;
}

static std::string trim(const std::string& s) {
    size_t start = 0;
    while (start < s.size() && (s[start] == ' ' || s[start] == '\t' || s[start] == '\r' || s[start] == '\n')) {
        ++start;
    }
    size_t end = s.size();
    while (end > start && (s[end - 1] == ' ' || s[end - 1] == '\t' || s[end - 1] == '\r' || s[end - 1] == '\n')) {
        --end;
    }
    return s.substr(start, end - start);
}

static std::string esc(const std::string& s) {
    std::string o;
    o.reserve(s.size() + 16);
    for (unsigned char c : s) {
        if (c == '"') {
            o += "\\\"";
        } else if (c == '\\') {
            o += "\\\\";
        } else if (c == '\n') {
            o += "\\n";
        } else if (c == '\r') {
            o += "\\r";
        } else if (c == '\t') {
            o += "\\t";
        } else if (c < 0x20) {
            char buf[8];
            std::snprintf(buf, sizeof(buf), "\\u%04x", static_cast<unsigned>(c));
            o += buf;
        } else {
            o.push_back(static_cast<char>(c));
        }
    }
    return o;
}

static std::string jsonBool(bool v) { return v ? "true" : "false"; }

static std::string parseKvField(const std::string& text, const char* key) {
    std::istringstream iss(text);
    std::string line;
    const size_t klen = std::strlen(key);
    while (std::getline(iss, line)) {
        if (line.size() > klen && line.compare(0, klen, key) == 0) {
            size_t colon = line.find(':', klen);
            if (colon != std::string::npos) {
                return trim(line.substr(colon + 1));
            }
        }
    }
    return "";
}

struct CpuCoreEntry {
    std::string processor;
    std::string model_name;
    std::string implementer;
    std::string architecture;
    std::string variant;
    std::string part;
    std::string revision;
    std::string features;
};

static std::vector<CpuCoreEntry> parseCpuCores(const std::string& cpuinfo) {
    std::vector<CpuCoreEntry> cores;
    CpuCoreEntry cur;
    bool active = false;
    auto flush = [&]() {
        if (active) {
            cores.push_back(cur);
            cur = CpuCoreEntry{};
            active = false;
        }
    };
    std::istringstream iss(cpuinfo);
    std::string line;
    while (std::getline(iss, line)) {
        std::string t = trim(line);
        if (t.empty()) {
            flush();
            continue;
        }
        size_t colon = t.find(':');
        if (colon == std::string::npos) continue;
        std::string k = trim(t.substr(0, colon));
        std::string v = trim(t.substr(colon + 1));
        if (k == "processor") {
            flush();
            active = true;
            cur.processor = v;
        } else if (active) {
            if (k == "model name") cur.model_name = v;
            else if (k == "CPU implementer") cur.implementer = v;
            else if (k == "CPU architecture") cur.architecture = v;
            else if (k == "CPU variant") cur.variant = v;
            else if (k == "CPU part") cur.part = v;
            else if (k == "CPU revision") cur.revision = v;
            else if (k == "Features") cur.features = v;
        }
    }
    flush();
    return cores;
}

static long long parseMemTotalKb(const std::string& mem_total_str) {
    if (mem_total_str.empty()) return 0;
    char* endp = nullptr;
    long long val = std::strtoll(mem_total_str.c_str(), &endp, 10);
    return (endp != mem_total_str.c_str() && val > 0) ? val : 0;
}

static void probeGles(std::string& vendor, std::string& renderer, std::string& version) {
    EGLDisplay dpy = eglGetDisplay(EGL_DEFAULT_DISPLAY);
    if (dpy == EGL_NO_DISPLAY) return;
    if (!eglInitialize(dpy, nullptr, nullptr)) return;

    const EGLint cfg_attr[] = {
        EGL_SURFACE_TYPE, EGL_PBUFFER_BIT,
        EGL_RENDERABLE_TYPE, EGL_OPENGL_ES2_BIT,
        EGL_NONE
    };
    EGLConfig cfg = nullptr;
    EGLint num_cfg = 0;
    if (eglChooseConfig(dpy, cfg_attr, &cfg, 1, &num_cfg) && num_cfg > 0) {
        const EGLint pb_attr[] = { EGL_WIDTH, 1, EGL_HEIGHT, 1, EGL_NONE };
        EGLSurface surf = eglCreatePbufferSurface(dpy, cfg, pb_attr);
        const EGLint ctx_attr[] = { EGL_CONTEXT_CLIENT_VERSION, 2, EGL_NONE };
        EGLContext ctx = eglCreateContext(dpy, cfg, EGL_NO_CONTEXT, ctx_attr);
        if (surf != EGL_NO_SURFACE && ctx != EGL_NO_CONTEXT &&
            eglMakeCurrent(dpy, surf, surf, ctx)) {
            const char* v = reinterpret_cast<const char*>(glGetString(GL_VENDOR));
            const char* r = reinterpret_cast<const char*>(glGetString(GL_RENDERER));
            const char* ver = reinterpret_cast<const char*>(glGetString(GL_VERSION));
            if (v) vendor = v;
            if (r) renderer = r;
            if (ver) version = ver;
            eglMakeCurrent(dpy, EGL_NO_SURFACE, EGL_NO_SURFACE, EGL_NO_CONTEXT);
        }
        if (ctx != EGL_NO_CONTEXT) eglDestroyContext(dpy, ctx);
        if (surf != EGL_NO_SURFACE) eglDestroySurface(dpy, surf);
    }
    eglTerminate(dpy);
}

static void probeVulkan(std::string& vendor_id, std::string& device_id, std::string& device_name) {
    VkApplicationInfo app{};
    app.sType = VK_STRUCTURE_TYPE_APPLICATION_INFO;
    app.pApplicationName = "DarkLorAudit";
    app.apiVersion = VK_API_VERSION_1_0;
    VkInstanceCreateInfo ci{};
    ci.sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO;
    ci.pApplicationInfo = &app;

    VkInstance inst = VK_NULL_HANDLE;
    if (vkCreateInstance(&ci, nullptr, &inst) != VK_SUCCESS || inst == VK_NULL_HANDLE) {
        return;
    }
    uint32_t count = 0;
    if (vkEnumeratePhysicalDevices(inst, &count, nullptr) == VK_SUCCESS && count > 0) {
        std::vector<VkPhysicalDevice> devs(count);
        if (vkEnumeratePhysicalDevices(inst, &count, devs.data()) == VK_SUCCESS && count > 0) {
            VkPhysicalDeviceProperties props{};
            vkGetPhysicalDeviceProperties(devs[0], &props);
            char hex[16];
            std::snprintf(hex, sizeof(hex), "0x%04x", props.vendorID);
            vendor_id = hex;
            std::snprintf(hex, sizeof(hex), "0x%04x", props.deviceID);
            device_id = hex;
            device_name = props.deviceName;
        }
    }
    vkDestroyInstance(inst, nullptr);
}

struct PropCollector {
    std::vector<std::pair<std::string, std::string>> entries;
};

static void onPropRead(void* cookie, const char* name, const char* value, uint32_t /*serial*/) {
    if (cookie == nullptr || name == nullptr || name[0] == '\0') return;
    auto* col = static_cast<PropCollector*>(cookie);
    col->entries.emplace_back(name, value != nullptr ? value : "");
}

static void onPropForeach(const prop_info* pi, void* cookie) {
    if (pi == nullptr || cookie == nullptr) return;
    __system_property_read_callback(pi, onPropRead, cookie);
}

extern "C" JNIEXPORT jstring JNICALL Java_com_darklor_audit_AuditCollector_nativeGetProp(
        JNIEnv* env, jclass, jstring keyObj) {
    if (keyObj == nullptr) return env->NewStringUTF("");
    const char* key = env->GetStringUTFChars(keyObj, nullptr);
    if (key == nullptr) return env->NewStringUTF("");
    char val[PROP_VALUE_MAX] = {};
    const int len = __system_property_get(key, val);
    env->ReleaseStringUTFChars(keyObj, key);
    if (len <= 0) return env->NewStringUTF("");
    return env->NewStringUTF(val);
}

extern "C" JNIEXPORT jstring JNICALL Java_com_darklor_audit_AuditCollector_nativeProbeJson(JNIEnv* env, jclass) {
    std::string cmdline = trim(readFile("/proc/cmdline"));
    std::string cpuinfo = readFile("/proc/cpuinfo");
    std::string meminfo = readFile("/proc/meminfo");
    std::string proc_version = trim(readFile("/proc/version"));
    std::string boot = trim(readFile("/proc/sys/kernel/random/boot_id"));
    std::string mac = trim(readFile("/sys/class/net/wlan0/address"));

    struct utsname uts{};
    std::string uts_sysname, uts_release, uts_version, uts_machine;
    if (uname(&uts) == 0) {
        uts_sysname = uts.sysname;
        uts_release = uts.release;
        uts_version = uts.version;
        uts_machine = uts.machine;
    }

    std::string soc_family = trim(readFile("/sys/devices/soc0/family"));
    std::string soc_machine = trim(readFile("/sys/devices/soc0/machine"));
    std::string soc_revision = trim(readFile("/sys/devices/soc0/revision"));
    std::string soc_id = trim(readFile("/sys/devices/soc0/soc_id"));

    std::string cpu_hw = parseKvField(cpuinfo, "Hardware");
    std::vector<CpuCoreEntry> cores = parseCpuCores(cpuinfo);
    std::string mem_total = parseKvField(meminfo, "MemTotal");
    long long mem_total_kb = parseMemTotalKb(mem_total);

    std::string gl_vendor, gl_renderer, gl_version;
    probeGles(gl_vendor, gl_renderer, gl_version);

    std::string vk_vendor_id, vk_device_id, vk_device_name;
    probeVulkan(vk_vendor_id, vk_device_id, vk_device_name);

    PropCollector prop_col;
    prop_col.entries.reserve(1500);
    __system_property_foreach(onPropForeach, &prop_col);
    std::sort(prop_col.entries.begin(), prop_col.entries.end(),
              [](const auto& a, const auto& b) { return a.first < b.first; });

    bool cache = exists("/cache/darklor/profile.kv");
    bool su = exists("/system/bin/su") || exists("/system/xbin/su");
    bool tun = exists("/sys/class/net/tun0");

    std::string j;
    j.reserve(160 * 1024);
    j += "{";
    j += "\"uid\":" + std::to_string(static_cast<unsigned long>(getuid())) + ",";
    j += "\"kernel\":{\"cmdline\":\"" + esc(cmdline) +
         "\",\"cpuinfo\":{\"hardware\":\"" + esc(cpu_hw) +
         "\",\"core_count\":" + std::to_string(cores.size()) +
         ",\"cores\":[";
    for (size_t i = 0; i < cores.size(); ++i) {
        if (i > 0) j += ",";
        const auto& c = cores[i];
        j += "{\"processor\":\"" + esc(c.processor) +
             "\",\"model_name\":\"" + esc(c.model_name) +
             "\",\"implementer\":\"" + esc(c.implementer) +
             "\",\"architecture\":\"" + esc(c.architecture) +
             "\",\"variant\":\"" + esc(c.variant) +
             "\",\"part\":\"" + esc(c.part) +
             "\",\"revision\":\"" + esc(c.revision) +
             "\",\"features\":\"" + esc(c.features) + "\"}";
    }
    j += "]},\"meminfo\":{\"mem_total\":\"" + esc(mem_total) +
         "\",\"mem_total_kb\":" + std::to_string(mem_total_kb) +
         "},\"uname\":{\"sysname\":\"" + esc(uts_sysname) +
         "\",\"release\":\"" + esc(uts_release) +
         "\",\"version\":\"" + esc(uts_version) +
         "\",\"machine\":\"" + esc(uts_machine) +
         "\"},\"proc_version\":\"" + esc(proc_version) +
         "\",\"soc0\":{\"family\":\"" + esc(soc_family) +
         "\",\"machine\":\"" + esc(soc_machine) +
         "\",\"revision\":\"" + esc(soc_revision) +
         "\",\"soc_id\":\"" + esc(soc_id) +
         "\"},\"boot_id\":\"" + esc(boot) +
         "\",\"wlan0_address\":\"" + esc(mac) +
         "\",\"battery\":{}},";

    j += "\"native_gfx_drm\":{\"gl_vendor\":\"" + esc(gl_vendor) +
         "\",\"gl_renderer\":\"" + esc(gl_renderer) +
         "\",\"gl_version\":\"" + esc(gl_version) +
         "\",\"vk_vendor_id\":\"" + esc(vk_vendor_id) +
         "\",\"vk_device_id\":\"" + esc(vk_device_id) +
         "\",\"vk_device_name\":\"" + esc(vk_device_name) +
         "\",\"widevine_device_unique_id_hex\":\"0000000000000000000000000000000000000000000000000000000000000000\"},";

    j += "\"stealth_integrity\":{\"can_read_darklor_cache\":" + jsonBool(cache) +
         ",\"can_connect_darklord_socket\":" + jsonBool(socketOk()) +
         ",\"su_found\":" + jsonBool(su) +
         ",\"tun0_present\":" + jsonBool(tun) +
         ",\"transport_vpn\":false,\"adb_enabled_visible\":\"0\",\"mock_location_visible\":\"0\",\"development_settings_visible\":\"0\",\"play_integrity\":{}},";

    constexpr size_t kMaxPropsJsonBytes = 220 * 1024;
    j += "\"all_props\":{";
    size_t props_bytes = 0;
    size_t props_emitted = 0;
    bool props_truncated = false;
    for (const auto& kv : prop_col.entries) {
        std::string item;
        if (props_emitted > 0) item += ",";
        item += "\"" + esc(kv.first) + "\":\"" + esc(kv.second) + "\"";
        if (props_bytes + item.size() > kMaxPropsJsonBytes) {
            props_truncated = true;
            break;
        }
        j += item;
        props_bytes += item.size();
        ++props_emitted;
    }
    j += "},\"all_props_count\":" + std::to_string(props_emitted) +
         ",\"all_props_total\":" + std::to_string(prop_col.entries.size()) +
         ",\"all_props_truncated\":" + jsonBool(props_truncated);
    j += "}";
    return env->NewStringUTF(j.c_str());
}
