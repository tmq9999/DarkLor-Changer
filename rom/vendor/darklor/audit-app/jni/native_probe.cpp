#include <jni.h>
#include <algorithm>
#include <cerrno>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fstream>
#include <set>
#include <sstream>
#include <string>
#include <utility>
#include <vector>
#include <arpa/inet.h>
#include <fcntl.h>
#include <netinet/in.h>
#include <poll.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/statfs.h>
#include <sys/system_properties.h>
#include <sys/un.h>
#include <sys/utsname.h>
#include <unistd.h>
#include <EGL/egl.h>
#include <GLES2/gl2.h>
#include <vulkan/vulkan.h>
#include <media/NdkMediaDrm.h>

#ifndef EGL_OPENGL_ES3_BIT_KHR
#define EGL_OPENGL_ES3_BIT_KHR 0x0040
#endif
#ifndef GL_SHADING_LANGUAGE_VERSION
#define GL_SHADING_LANGUAGE_VERSION 0x8B8C
#endif
#ifndef GL_NUM_EXTENSIONS
#define GL_NUM_EXTENSIONS 0x821D
#endif
#ifndef GL_SHADER_BINARY_FORMATS
#define GL_SHADER_BINARY_FORMATS 0x8DF8
#endif
#ifndef GL_NUM_SHADER_BINARY_FORMATS
#define GL_NUM_SHADER_BINARY_FORMATS 0x8DF9
#endif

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

static std::string errnoToTag(int err) {
    switch (err) {
        case ENOENT: return "ENOENT";
        case EACCES: return "EACCES";
        case EPERM: return "EPERM";
        case ENOTDIR: return "ENOTDIR";
        default: return "ERR_" + std::to_string(err);
    }
}

static std::string statErrnoTag(const char* p, bool use_lstat) {
    struct stat st{};
    errno = 0;
    const int rc = use_lstat ? lstat(p, &st) : stat(p, &st);
    if (rc == 0) return "OK";
    return errnoToTag(errno);
}

static std::string openReadErrnoTag(const char* p) {
    errno = 0;
    const int fd = open(p, O_RDONLY | O_CLOEXEC);
    if (fd >= 0) {
        close(fd);
        return "OK";
    }
    return errnoToTag(errno);
}

static bool socketOk() {
    int fd = socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC, 0);
    if (fd < 0) return false;
    sockaddr_un a{};
    a.sun_family = AF_UNIX;
    std::strncpy(a.sun_path, "/dev/socket/darklord", sizeof(a.sun_path) - 1);
    bool ok = connect(fd, reinterpret_cast<sockaddr*>(&a), sizeof(a)) == 0;
    close(fd);
    return ok;
}

struct LoopbackProbeResult {
    bool tcp_connected = false;
    bool rpc_accepted = false;
    std::string status;
};

static LoopbackProbeResult probeLoopbackTcp(uint16_t port, bool send_rpc_challenge) {
    LoopbackProbeResult res{};
    int fd = socket(AF_INET, SOCK_STREAM | SOCK_NONBLOCK | SOCK_CLOEXEC, 0);
    if (fd < 0) {
        res.status = "SOCKET_" + errnoToTag(errno);
        return res;
    }
    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_port = htons(port);
    addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);

    errno = 0;
    int rc = connect(fd, reinterpret_cast<sockaddr*>(&addr), sizeof(addr));
    if (rc < 0 && errno == EINPROGRESS) {
        pollfd pfd{};
        pfd.fd = fd;
        pfd.events = POLLOUT;
        int prc = poll(&pfd, 1, 200);
        if (prc <= 0) {
            res.status = prc == 0 ? "TIMEOUT" : ("POLL_" + errnoToTag(errno));
            close(fd);
            return res;
        }
        int so_err = 0;
        socklen_t so_len = sizeof(so_err);
        if (getsockopt(fd, SOL_SOCKET, SO_ERROR, &so_err, &so_len) < 0 || so_err != 0) {
            res.status = "CONN_" + errnoToTag(so_err != 0 ? so_err : errno);
            close(fd);
            return res;
        }
        rc = 0;
    } else if (rc < 0) {
        res.status = "CONN_" + errnoToTag(errno);
        close(fd);
        return res;
    }

    res.tcp_connected = true;
    res.status = "CONNECTED";
    if (send_rpc_challenge) {
        static const char kBody[] =
            "{\"id\":\"audit\",\"cmd\":\"AUTH_CHALLENGE\",\"payload\":{},\"stream_bytes\":0}";
        const uint32_t len = static_cast<uint32_t>(sizeof(kBody) - 1);
        uint8_t frame[4 + sizeof(kBody) - 1];
        frame[0] = static_cast<uint8_t>((len >> 24) & 0xff);
        frame[1] = static_cast<uint8_t>((len >> 16) & 0xff);
        frame[2] = static_cast<uint8_t>((len >> 8) & 0xff);
        frame[3] = static_cast<uint8_t>(len & 0xff);
        std::memcpy(frame + 4, kBody, len);
        (void)send(fd, frame, sizeof(frame), MSG_NOSIGNAL);

        pollfd rfd{};
        rfd.fd = fd;
        rfd.events = POLLIN;
        if (poll(&rfd, 1, 200) > 0) {
            char rbuf[256] = {};
            ssize_t n = recv(fd, rbuf, sizeof(rbuf) - 1, 0);
            if (n > 0) {
                res.rpc_accepted = true;
                res.status = "RPC_RESPONSE_LEAK";
            } else {
                res.status = "CONNECTED_THEN_CLOSED";
            }
        } else {
            res.status = "CONNECTED_NO_REPLY";
        }
    }
    close(fd);
    return res;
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

static std::string toLowerAscii(std::string s) {
    for (char& ch : s) {
        if (ch >= 'A' && ch <= 'Z') ch = static_cast<char>(ch - 'A' + 'a');
    }
    return s;
}

static std::string bytesToHex(const uint8_t* data, size_t len) {
    std::string out;
    out.reserve(len * 2);
    char buf[4];
    for (size_t i = 0; i < len; ++i) {
        std::snprintf(buf, sizeof(buf), "%02x", static_cast<unsigned>(data[i]));
        out += buf;
    }
    return out;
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

static std::string jsonStringArray(const std::vector<std::string>& items) {
    std::string out = "[";
    for (size_t i = 0; i < items.size(); ++i) {
        if (i > 0) out += ",";
        out += "\"" + esc(items[i]) + "\"";
    }
    out += "]";
    return out;
}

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

struct MidrEl1Info {
    std::string raw_hex;
    std::string implementer;
    std::string variant;
    std::string architecture;
    std::string part;
    std::string revision;
};

static MidrEl1Info probeMidrEl1() {
    MidrEl1Info info{};
#if defined(__aarch64__)
    uint64_t val = 0;
    __asm__ __volatile__("mrs %0, midr_el1" : "=r"(val));
    char buf[24];
    std::snprintf(buf, sizeof(buf), "0x%016llx", static_cast<unsigned long long>(val));
    info.raw_hex = buf;
    std::snprintf(buf, sizeof(buf), "0x%02x", static_cast<unsigned>((val >> 24) & 0xffU));
    info.implementer = buf;
    std::snprintf(buf, sizeof(buf), "0x%x", static_cast<unsigned>((val >> 20) & 0xfU));
    info.variant = buf;
    std::snprintf(buf, sizeof(buf), "%u", static_cast<unsigned>((val >> 16) & 0xfU));
    info.architecture = buf;
    std::snprintf(buf, sizeof(buf), "0x%03x", static_cast<unsigned>((val >> 4) & 0xfffU));
    info.part = buf;
    std::snprintf(buf, sizeof(buf), "%u", static_cast<unsigned>(val & 0xfU));
    info.revision = buf;
#endif
    return info;
}

struct CpuCoreEntry {
    std::string processor;
    std::string model_name;
    std::string bogomips;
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
            else if (k == "BogoMIPS") cur.bogomips = v;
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

struct CpuFreqClusterEntry {
    int cpu = 0;
    std::string cpuinfo_max_freq;
    std::string scaling_max_freq;
    std::string scaling_cur_freq;
    std::string scaling_driver;
    std::string scaling_available_frequencies;
};

static std::vector<CpuFreqClusterEntry> probeCpuFreq() {
    std::vector<CpuFreqClusterEntry> out;
    for (int cpu = 0; cpu < 8; ++cpu) {
        std::string base = "/sys/devices/system/cpu/cpu" + std::to_string(cpu) + "/cpufreq/";
        std::string max_f = trim(readFile((base + "cpuinfo_max_freq").c_str()));
        std::string smax_f = trim(readFile((base + "scaling_max_freq").c_str()));
        std::string scur_f = trim(readFile((base + "scaling_cur_freq").c_str()));
        std::string drv = trim(readFile((base + "scaling_driver").c_str()));
        std::string avail = trim(readFile((base + "scaling_available_frequencies").c_str()));
        if (max_f.empty() && smax_f.empty() && drv.empty() && avail.empty()) continue;
        CpuFreqClusterEntry e{};
        e.cpu = cpu;
        e.cpuinfo_max_freq = max_f;
        e.scaling_max_freq = smax_f;
        e.scaling_cur_freq = scur_f;
        e.scaling_driver = drv;
        e.scaling_available_frequencies = avail;
        out.push_back(std::move(e));
    }
    return out;
}

static long long parseMemTotalKb(const std::string& mem_total_str) {
    if (mem_total_str.empty()) return 0;
    char* endp = nullptr;
    long long val = std::strtoll(mem_total_str.c_str(), &endp, 10);
    return (endp != mem_total_str.c_str() && val > 0) ? val : 0;
}

static std::vector<std::string> parseProcNetDevIfaces() {
    std::vector<std::string> out;
    std::istringstream iss(readFile("/proc/net/dev"));
    std::string line;
    while (std::getline(iss, line)) {
        size_t colon = line.find(':');
        if (colon == std::string::npos) continue;
        std::string iface = trim(line.substr(0, colon));
        if (!iface.empty()) out.push_back(iface);
    }
    return out;
}

static std::vector<std::string> parseLastTokenIfaces(const char* path, bool skip_header) {
    std::set<std::string> uniq;
    std::istringstream iss(readFile(path));
    std::string line;
    bool first = true;
    while (std::getline(iss, line)) {
        if (first && skip_header) {
            first = false;
            continue;
        }
        first = false;
        std::istringstream ls(line);
        std::string tok, first_tok, last_tok;
        while (ls >> tok) {
            if (first_tok.empty()) first_tok = tok;
            last_tok = tok;
        }
        if (std::strcmp(path, "/proc/net/route") == 0) {
            if (!first_tok.empty()) uniq.insert(first_tok);
        } else if (!last_tok.empty()) {
            uniq.insert(last_tok);
        }
    }
    return std::vector<std::string>(uniq.begin(), uniq.end());
}

static std::vector<int> scanExposedProcNetPorts() {
    static const int kWatchPorts[] = {41935, 41936, 12345, 5555, 27015};
    std::set<int> exposed;
    const char* files[] = {"/proc/net/tcp", "/proc/net/tcp6", "/proc/net/udp", "/proc/net/udp6"};
    for (const char* path : files) {
        std::istringstream iss(readFile(path));
        std::string line;
        bool header = true;
        while (std::getline(iss, line)) {
            if (header) {
                header = false;
                continue;
            }
            std::istringstream ls(line);
            std::string sl, local_addr;
            if (!(ls >> sl >> local_addr)) continue;
            size_t colon = local_addr.rfind(':');
            if (colon == std::string::npos) continue;
            char* endp = nullptr;
            unsigned long port = std::strtoul(local_addr.c_str() + colon + 1, &endp, 16);
            if (endp == local_addr.c_str() + colon + 1) continue;
            for (int wp : kWatchPorts) {
                if (static_cast<int>(port) == wp) exposed.insert(wp);
            }
        }
    }
    return std::vector<int>(exposed.begin(), exposed.end());
}

static std::vector<std::string> parseProcInputDeviceNames() {
    std::vector<std::string> out;
    std::istringstream iss(readFile("/proc/bus/input/devices"));
    std::string line;
    const std::string prefix = "N: Name=\"";
    while (std::getline(iss, line)) {
        std::string t = trim(line);
        if (t.compare(0, prefix.size(), prefix) == 0 && t.size() > prefix.size()) {
            std::string nm = t.substr(prefix.size());
            if (!nm.empty() && nm.back() == '"') nm.pop_back();
            out.push_back(nm);
        }
    }
    return out;
}

struct GlesProbeResult {
    std::string vendor;
    std::string renderer;
    std::string version;
    std::string sl_version;
    std::string extensions;
    std::string egl_extensions;
    int context_major = 0;
    int ext_indexed_count = 0;
    std::vector<std::string> ext_indexed_arm_mali;
    std::vector<std::string> shader_binary_formats;
};

static GlesProbeResult probeGles() {
    GlesProbeResult out{};
    EGLDisplay dpy = eglGetDisplay(EGL_DEFAULT_DISPLAY);
    if (dpy == EGL_NO_DISPLAY) return out;
    if (!eglInitialize(dpy, nullptr, nullptr)) return out;

    const char* egl_ext = eglQueryString(dpy, EGL_EXTENSIONS);
    if (egl_ext != nullptr) out.egl_extensions = egl_ext;

    EGLConfig cfg = nullptr;
    EGLint num_cfg = 0;
    EGLContext ctx = EGL_NO_CONTEXT;
    EGLSurface surf = EGL_NO_SURFACE;
    const EGLint pb_attr[] = {EGL_WIDTH, 1, EGL_HEIGHT, 1, EGL_NONE};

    const EGLint cfg_es3[] = {
        EGL_SURFACE_TYPE, EGL_PBUFFER_BIT,
        EGL_RENDERABLE_TYPE, EGL_OPENGL_ES3_BIT_KHR,
        EGL_NONE
    };
    if (eglChooseConfig(dpy, cfg_es3, &cfg, 1, &num_cfg) && num_cfg > 0) {
        const EGLint ctx_es3[] = {EGL_CONTEXT_CLIENT_VERSION, 3, EGL_NONE};
        ctx = eglCreateContext(dpy, cfg, EGL_NO_CONTEXT, ctx_es3);
        if (ctx != EGL_NO_CONTEXT) {
            surf = eglCreatePbufferSurface(dpy, cfg, pb_attr);
            out.context_major = 3;
        }
    }
    if (ctx == EGL_NO_CONTEXT) {
        const EGLint cfg_es2[] = {
            EGL_SURFACE_TYPE, EGL_PBUFFER_BIT,
            EGL_RENDERABLE_TYPE, EGL_OPENGL_ES2_BIT,
            EGL_NONE
        };
        if (eglChooseConfig(dpy, cfg_es2, &cfg, 1, &num_cfg) && num_cfg > 0) {
            const EGLint ctx_es2[] = {EGL_CONTEXT_CLIENT_VERSION, 2, EGL_NONE};
            ctx = eglCreateContext(dpy, cfg, EGL_NO_CONTEXT, ctx_es2);
            if (ctx != EGL_NO_CONTEXT) {
                surf = eglCreatePbufferSurface(dpy, cfg, pb_attr);
                out.context_major = 2;
            }
        }
    }

    if (surf != EGL_NO_SURFACE && ctx != EGL_NO_CONTEXT &&
        eglMakeCurrent(dpy, surf, surf, ctx)) {
        const char* v = reinterpret_cast<const char*>(glGetString(GL_VENDOR));
        const char* r = reinterpret_cast<const char*>(glGetString(GL_RENDERER));
        const char* ver = reinterpret_cast<const char*>(glGetString(GL_VERSION));
        const char* sl = reinterpret_cast<const char*>(glGetString(GL_SHADING_LANGUAGE_VERSION));
        const char* ext = reinterpret_cast<const char*>(glGetString(GL_EXTENSIONS));
        if (v != nullptr) out.vendor = v;
        if (r != nullptr) out.renderer = r;
        if (ver != nullptr) out.version = ver;
        if (sl != nullptr) out.sl_version = sl;
        if (ext != nullptr) out.extensions = ext;

        using PfnGlGetStringi = const GLubyte* (GL_APIENTRY*)(GLenum, GLuint);
        auto pfn_get_stringi = reinterpret_cast<PfnGlGetStringi>(eglGetProcAddress("glGetStringi"));
        if (out.context_major >= 3 && pfn_get_stringi != nullptr) {
            GLint n_ext = 0;
            glGetIntegerv(GL_NUM_EXTENSIONS, &n_ext);
            if (n_ext > 0 && n_ext < 4096) {
                out.ext_indexed_count = static_cast<int>(n_ext);
                for (GLint i = 0; i < n_ext; ++i) {
                    const char* item = reinterpret_cast<const char*>(
                        pfn_get_stringi(GL_EXTENSIONS, static_cast<GLuint>(i)));
                    if (item == nullptr) continue;
                    std::string low = toLowerAscii(item);
                    if (low.find("mali") != std::string::npos ||
                        low.find("gl_arm_") != std::string::npos) {
                        out.ext_indexed_arm_mali.emplace_back(item);
                    }
                }
            }
        }

        GLint n_bin = 0;
        glGetIntegerv(GL_NUM_SHADER_BINARY_FORMATS, &n_bin);
        if (n_bin > 0 && n_bin <= 64) {
            std::vector<GLint> fmts(static_cast<size_t>(n_bin), 0);
            glGetIntegerv(GL_SHADER_BINARY_FORMATS, fmts.data());
            for (GLint f : fmts) {
                char hex[16];
                std::snprintf(hex, sizeof(hex), "0x%x", static_cast<unsigned>(f));
                out.shader_binary_formats.emplace_back(hex);
            }
        }

        eglMakeCurrent(dpy, EGL_NO_SURFACE, EGL_NO_SURFACE, EGL_NO_CONTEXT);
    }
    if (ctx != EGL_NO_CONTEXT) eglDestroyContext(dpy, ctx);
    if (surf != EGL_NO_SURFACE) eglDestroySurface(dpy, surf);
    eglTerminate(dpy);
    return out;
}

struct DarklorVkConformanceVer {
    uint8_t major;
    uint8_t minor;
    uint8_t subminor;
    uint8_t patch;
};

struct DarklorVkDriverProps {
    VkStructureType sType;
    void* pNext;
    uint32_t driverID;
    char driverName[256];
    char driverInfo[256];
    DarklorVkConformanceVer conformanceVersion;
};

struct DarklorVkIdProps {
    VkStructureType sType;
    void* pNext;
    uint8_t deviceUUID[VK_UUID_SIZE];
    uint8_t driverUUID[VK_UUID_SIZE];
    uint8_t deviceLUID[8];
    uint32_t deviceNodeMask;
    VkBool32 deviceLUIDValid;
};

struct DarklorVkProps2 {
    VkStructureType sType;
    void* pNext;
    VkPhysicalDeviceProperties properties;
};

struct VulkanProbeResult {
    std::string vendor_id;
    std::string device_id;
    std::string device_name;
    std::string api_version;
    std::string driver_version;
    std::string pipeline_cache_uuid_hex;
    std::string device_uuid_hex;
    std::string driver_uuid_hex;
    uint32_t driver_id = 0;
    std::string driver_name;
    std::string driver_info;
};

static VulkanProbeResult probeVulkan() {
    VulkanProbeResult out{};
    VkApplicationInfo app{};
    app.sType = VK_STRUCTURE_TYPE_APPLICATION_INFO;
    app.pApplicationName = "DarkLorAudit";
    app.apiVersion = VK_MAKE_VERSION(1, 1, 0);
    VkInstanceCreateInfo ci{};
    ci.sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO;
    ci.pApplicationInfo = &app;

    VkInstance inst = VK_NULL_HANDLE;
    if (vkCreateInstance(&ci, nullptr, &inst) != VK_SUCCESS || inst == VK_NULL_HANDLE) {
        app.apiVersion = VK_API_VERSION_1_0;
        if (vkCreateInstance(&ci, nullptr, &inst) != VK_SUCCESS || inst == VK_NULL_HANDLE) {
            return out;
        }
    }

    uint32_t count = 0;
    if (vkEnumeratePhysicalDevices(inst, &count, nullptr) == VK_SUCCESS && count > 0) {
        std::vector<VkPhysicalDevice> devs(count);
        if (vkEnumeratePhysicalDevices(inst, &count, devs.data()) == VK_SUCCESS && count > 0) {
            VkPhysicalDeviceProperties props{};
            vkGetPhysicalDeviceProperties(devs[0], &props);
            char hex[20];
            std::snprintf(hex, sizeof(hex), "0x%04x", static_cast<unsigned>(props.vendorID));
            out.vendor_id = hex;
            std::snprintf(hex, sizeof(hex), "0x%04x", static_cast<unsigned>(props.deviceID));
            out.device_id = hex;
            out.device_name = props.deviceName;
            std::snprintf(hex, sizeof(hex), "0x%08x", static_cast<unsigned>(props.apiVersion));
            out.api_version = hex;
            std::snprintf(hex, sizeof(hex), "0x%08x", static_cast<unsigned>(props.driverVersion));
            out.driver_version = hex;
            out.pipeline_cache_uuid_hex = bytesToHex(props.pipelineCacheUUID, VK_UUID_SIZE);

            using PfnGetProps2 = void (VKAPI_PTR*)(VkPhysicalDevice, DarklorVkProps2*);
            PFN_vkVoidFunction raw_fn = vkGetInstanceProcAddr(inst, "vkGetPhysicalDeviceProperties2");
            if (raw_fn == nullptr) {
                raw_fn = vkGetInstanceProcAddr(inst, "vkGetPhysicalDeviceProperties2KHR");
            }
            if (raw_fn != nullptr) {
                auto pfn_props2 = reinterpret_cast<PfnGetProps2>(raw_fn);
                DarklorVkDriverProps drv_props{};
                drv_props.sType = static_cast<VkStructureType>(1000196000);
                drv_props.pNext = nullptr;

                DarklorVkIdProps id_props{};
                id_props.sType = static_cast<VkStructureType>(1000071004);
                id_props.pNext = &drv_props;

                DarklorVkProps2 props2{};
                props2.sType = static_cast<VkStructureType>(1000059001);
                props2.pNext = &id_props;

                pfn_props2(devs[0], &props2);
                out.device_uuid_hex = bytesToHex(id_props.deviceUUID, VK_UUID_SIZE);
                out.driver_uuid_hex = bytesToHex(id_props.driverUUID, VK_UUID_SIZE);
                out.driver_id = drv_props.driverID;
                drv_props.driverName[sizeof(drv_props.driverName) - 1] = '\0';
                drv_props.driverInfo[sizeof(drv_props.driverInfo) - 1] = '\0';
                out.driver_name = drv_props.driverName;
                out.driver_info = drv_props.driverInfo;
            }
        }
    }
    vkDestroyInstance(inst, nullptr);
    return out;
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
    std::string sysctl_osrelease = trim(readFile("/proc/sys/kernel/osrelease"));
    std::string sysctl_version = trim(readFile("/proc/sys/kernel/version"));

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
    MidrEl1Info midr = probeMidrEl1();
    std::vector<CpuFreqClusterEntry> cpufreq = probeCpuFreq();
    std::string mem_total = parseKvField(meminfo, "MemTotal");
    long long mem_total_kb = parseMemTotalKb(mem_total);

    struct statfs data_sfs{};
    uint64_t statfs_data_total_bytes = 0;
    uint64_t statfs_data_avail_bytes = 0;
    std::string statfs_data_ftype_hex;
    if (statfs("/data", &data_sfs) == 0) {
        statfs_data_total_bytes =
            static_cast<uint64_t>(data_sfs.f_blocks) * static_cast<uint64_t>(data_sfs.f_bsize);
        statfs_data_avail_bytes =
            static_cast<uint64_t>(data_sfs.f_bavail) * static_cast<uint64_t>(data_sfs.f_bsize);
        char fbuf[24];
        std::snprintf(fbuf, sizeof(fbuf), "0x%llx",
                      static_cast<unsigned long long>(data_sfs.f_type));
        statfs_data_ftype_hex = fbuf;
    }
    std::string sda_model = trim(readFile("/sys/block/sda/device/model"));
    std::string sda_vendor = trim(readFile("/sys/block/sda/device/vendor"));

    std::string mounts_raw = readFile("/proc/mounts");
    std::string mounts_low = toLowerAscii(mounts_raw);
    bool has_efs_mount = (mounts_low.find("/efs ") != std::string::npos) ||
                         (mounts_low.find("/mnt/vendor/efs") != std::string::npos) ||
                         (mounts_low.find("/cpefs") != std::string::npos);
    bool has_11120000_ufs = mounts_low.find("11120000.ufs") != std::string::npos;

    std::string proc_misc_low = toLowerAscii(readFile("/proc/misc"));
    bool proc_misc_darklor = proc_misc_low.find("darklor") != std::string::npos;

    std::vector<std::string> proc_net_dev_ifaces = parseProcNetDevIfaces();
    std::vector<std::string> if_inet6_ifaces = parseLastTokenIfaces("/proc/net/if_inet6", false);
    std::vector<std::string> route_ifaces = parseLastTokenIfaces("/proc/net/route", true);
    std::vector<int> exposed_ports = scanExposedProcNetPorts();
    std::vector<std::string> input_names = parseProcInputDeviceNames();

    GlesProbeResult gl = probeGles();
    VulkanProbeResult vk = probeVulkan();

    PropCollector prop_col;
    prop_col.entries.reserve(1500);
    __system_property_foreach(onPropForeach, &prop_col);
    std::sort(prop_col.entries.begin(), prop_col.entries.end(),
              [](const auto& a, const auto& b) { return a.first < b.first; });

    bool cache = exists("/cache/darklor/profile.kv");
    bool su = exists("/system/bin/su") || exists("/system/xbin/su");
    bool tun = exists("/sys/class/net/tun0");
    LoopbackProbeResult lb_41935 = probeLoopbackTcp(41935, true);
    LoopbackProbeResult lb_12345 = probeLoopbackTcp(12345, false);

    static const char* kVfsPaths[] = {
        "/cache/darklor",
        "/cache/darklor/profile.kv",
        "/cache/darklor/keybox.xml",
        "/cache/darklor/pif.json",
        "/dev/darklor_ctl",
        "/dev/socket/darklord",
        "/sys/class/misc/darklor_ctl",
        "/sys/kernel/gpu",
        "/sys/kernel/gpu/gpu_model",
        "/system/etc/init/init.darklor.rc",
        "/system/bin/darklor_scrcpy.sh",
        "/system/bin/darklor_boot_screen.sh",
        "/sys/class/net/rndis0",
        "/sys/class/net/ncm0",
    };

    std::string j;
    j.reserve(192 * 1024);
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
             "\",\"bogomips\":\"" + esc(c.bogomips) +
             "\",\"implementer\":\"" + esc(c.implementer) +
             "\",\"architecture\":\"" + esc(c.architecture) +
             "\",\"variant\":\"" + esc(c.variant) +
             "\",\"part\":\"" + esc(c.part) +
             "\",\"revision\":\"" + esc(c.revision) +
             "\",\"features\":\"" + esc(c.features) + "\"}";
    }
    j += "]},\"midr_el1\":{\"raw_hex\":\"" + esc(midr.raw_hex) +
         "\",\"implementer\":\"" + esc(midr.implementer) +
         "\",\"variant\":\"" + esc(midr.variant) +
         "\",\"architecture\":\"" + esc(midr.architecture) +
         "\",\"part\":\"" + esc(midr.part) +
         "\",\"revision\":\"" + esc(midr.revision) +
         "\"},\"cpufreq\":[";
    for (size_t i = 0; i < cpufreq.size(); ++i) {
        if (i > 0) j += ",";
        const auto& cf = cpufreq[i];
        j += "{\"cpu\":" + std::to_string(cf.cpu) +
             ",\"cpuinfo_max_freq\":\"" + esc(cf.cpuinfo_max_freq) +
             "\",\"scaling_max_freq\":\"" + esc(cf.scaling_max_freq) +
             "\",\"scaling_cur_freq\":\"" + esc(cf.scaling_cur_freq) +
             "\",\"scaling_driver\":\"" + esc(cf.scaling_driver) +
             "\",\"scaling_available_frequencies\":\"" + esc(cf.scaling_available_frequencies) + "\"}";
    }
    j += "],\"meminfo\":{\"mem_total\":\"" + esc(mem_total) +
         "\",\"mem_total_kb\":" + std::to_string(mem_total_kb) +
         "},\"uname\":{\"sysname\":\"" + esc(uts_sysname) +
         "\",\"release\":\"" + esc(uts_release) +
         "\",\"version\":\"" + esc(uts_version) +
         "\",\"machine\":\"" + esc(uts_machine) +
         "\"},\"sysctl\":{\"osrelease\":\"" + esc(sysctl_osrelease) +
         "\",\"version\":\"" + esc(sysctl_version) +
         "\"},\"proc_version\":\"" + esc(proc_version) +
         "\",\"soc0\":{\"family\":\"" + esc(soc_family) +
         "\",\"machine\":\"" + esc(soc_machine) +
         "\",\"revision\":\"" + esc(soc_revision) +
         "\",\"soc_id\":\"" + esc(soc_id) +
         "\"},\"storage\":{\"statfs_data_total_bytes\":" + std::to_string(statfs_data_total_bytes) +
         ",\"statfs_data_avail_bytes\":" + std::to_string(statfs_data_avail_bytes) +
         ",\"statfs_data_ftype\":\"" + esc(statfs_data_ftype_hex) +
         "\",\"sda_model\":\"" + esc(sda_model) +
         "\",\"sda_vendor\":\"" + esc(sda_vendor) +
         "\",\"has_efs_mount\":" + jsonBool(has_efs_mount) +
         ",\"has_11120000_ufs\":" + jsonBool(has_11120000_ufs) +
         "},\"net\":{\"proc_net_dev_ifaces\":" + jsonStringArray(proc_net_dev_ifaces) +
         ",\"if_inet6_ifaces\":" + jsonStringArray(if_inet6_ifaces) +
         ",\"route_ifaces\":" + jsonStringArray(route_ifaces) +
         ",\"proc_net_exposed_ports\":[";
    for (size_t i = 0; i < exposed_ports.size(); ++i) {
        if (i > 0) j += ",";
        j += std::to_string(exposed_ports[i]);
    }
    j += "]},\"input_device_names\":" + jsonStringArray(input_names) +
         ",\"proc_misc_darklor_visible\":" + jsonBool(proc_misc_darklor) +
         ",\"boot_id\":\"" + esc(boot) +
         "\",\"wlan0_address\":\"" + esc(mac) +
         "\",\"battery\":{}},";

    j += "\"native_gfx_drm\":{\"gl_vendor\":\"" + esc(gl.vendor) +
         "\",\"gl_renderer\":\"" + esc(gl.renderer) +
         "\",\"gl_version\":\"" + esc(gl.version) +
         "\",\"gl_sl_version\":\"" + esc(gl.sl_version) +
         "\",\"gl_context_major\":" + std::to_string(gl.context_major) +
         ",\"gl_extensions\":\"" + esc(gl.extensions) +
         "\",\"egl_extensions\":\"" + esc(gl.egl_extensions) +
         "\",\"gl_ext_indexed_count\":" + std::to_string(gl.ext_indexed_count) +
         ",\"gl_ext_indexed_arm_mali\":" + jsonStringArray(gl.ext_indexed_arm_mali) +
         ",\"gl_shader_binary_formats\":" + jsonStringArray(gl.shader_binary_formats) +
         ",\"vk_vendor_id\":\"" + esc(vk.vendor_id) +
         "\",\"vk_device_id\":\"" + esc(vk.device_id) +
         "\",\"vk_device_name\":\"" + esc(vk.device_name) +
         "\",\"vk_api_version\":\"" + esc(vk.api_version) +
         "\",\"vk_driver_version\":\"" + esc(vk.driver_version) +
         "\",\"vk_pipeline_cache_uuid_hex\":\"" + esc(vk.pipeline_cache_uuid_hex) +
         "\",\"vk_device_uuid_hex\":\"" + esc(vk.device_uuid_hex) +
         "\",\"vk_driver_uuid_hex\":\"" + esc(vk.driver_uuid_hex) +
         "\",\"vk_driver_id\":" + std::to_string(vk.driver_id) +
         ",\"vk_driver_name\":\"" + esc(vk.driver_name) +
         "\",\"vk_driver_info\":\"" + esc(vk.driver_info) +
         "\",\"widevine_device_unique_id_hex\":\"0000000000000000000000000000000000000000000000000000000000000000\"},";

    j += "\"stealth_integrity\":{\"can_read_darklor_cache\":" + jsonBool(cache) +
         ",\"can_connect_darklord_socket\":" + jsonBool(socketOk()) +
         ",\"su_found\":" + jsonBool(su) +
         ",\"tun0_present\":" + jsonBool(tun) +
         ",\"loopback_41935_tcp_connected\":" + jsonBool(lb_41935.tcp_connected) +
         ",\"loopback_41935_rpc_accepted\":" + jsonBool(lb_41935.rpc_accepted) +
         ",\"loopback_41935_status\":\"" + esc(lb_41935.status) +
         "\",\"loopback_12345_tcp_connected\":" + jsonBool(lb_12345.tcp_connected) +
         ",\"loopback_12345_status\":\"" + esc(lb_12345.status) +
         "\",\"vfs_errno\":{";
    for (size_t i = 0; i < sizeof(kVfsPaths) / sizeof(kVfsPaths[0]); ++i) {
        if (i > 0) j += ",";
        const char* vp = kVfsPaths[i];
        j += "\"" + esc(vp) + "\":{\"stat\":\"" + esc(statErrnoTag(vp, false)) +
             "\",\"lstat\":\"" + esc(statErrnoTag(vp, true)) +
             "\",\"open\":\"" + esc(openReadErrnoTag(vp)) + "\"}";
    }
    j += "},\"transport_vpn\":false,\"adb_enabled_visible\":\"0\",\"mock_location_visible\":\"0\",\"development_settings_visible\":\"0\",\"play_integrity\":{}},";

    constexpr size_t kMaxPropsJsonBytes = 200 * 1024;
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
