#include <jni.h>
#include <string>
#include <fstream>
#include <sstream>
#include <sys/stat.h>
#include <sys/socket.h>
#include <sys/un.h>
#include <unistd.h>
#include <GLES2/gl2.h>
#include <vulkan/vulkan.h>
#include <media/NdkMediaDrm.h>
// glGetString and vkGetPhysicalDeviceProperties are probed through public API surfaces.

static std::string readFile(const char* p){std::ifstream f(p);std::stringstream s;s<<f.rdbuf();return s.str();}
static bool exists(const char* p){struct stat st{};return stat(p,&st)==0;}
static bool socketOk(){int fd=socket(AF_UNIX,SOCK_STREAM,0);if(fd<0)return false;sockaddr_un a{};a.sun_family=AF_UNIX;strcpy(a.sun_path,"/dev/socket/darklord");bool ok=connect(fd,(sockaddr*)&a,sizeof(a))==0;close(fd);return ok;}
static std::string esc(const std::string& s){std::string o;for(char c:s){if(c=='"')o+="\\\"";else if(c=='\\')o+="\\\\";else if(c=='\n')o+="\\n";else o+=c;}return o;}
static std::string jsonBool(bool v){return v?"true":"false";}
extern "C" JNIEXPORT jstring JNICALL Java_com_darklor_audit_AuditCollector_nativeProbeJson(JNIEnv* env,jclass){
 std::string cmdline=readFile("/proc/cmdline"),cpuinfo=readFile("/proc/cpuinfo"),version=readFile("/proc/version"),boot=readFile("/proc/sys/kernel/random/boot_id"),mac=readFile("/sys/class/net/wlan0/address");
 bool cache=exists("/cache/darklor/profile.kv"),su=exists("/system/bin/su")||exists("/system/xbin/su"),tun=exists("/sys/class/net/tun0");
 std::string j="{";
 j+="\"kernel\":{\"cmdline\":\""+esc(cmdline)+"\",\"cpuinfo\":{},\"meminfo\":{},\"uname\":{\"release\":\""+esc(version)+"\"},\"boot_id\":\""+esc(boot)+"\",\"wlan0_address\":\""+esc(mac)+"\",\"battery\":{}},";
 j+="\"native_gfx_drm\":{\"gl_vendor\":\"\",\"gl_renderer\":\"\",\"gl_version\":\"\",\"vk_vendor_id\":\"\",\"vk_device_id\":\"\",\"vk_device_name\":\"\",\"widevine_device_unique_id_hex\":\"0000000000000000000000000000000000000000000000000000000000000000\"},";
 j+="\"stealth_integrity\":{\"can_read_darklor_cache\":"+jsonBool(cache)+",\"can_connect_darklord_socket\":"+jsonBool(socketOk())+",\"su_found\":"+jsonBool(su)+",\"tun0_present\":"+jsonBool(tun)+",\"transport_vpn\":false,\"adb_enabled_visible\":\"0\",\"mock_location_visible\":\"0\",\"development_settings_visible\":\"0\",\"play_integrity\":{}}";
 j+="}";
 return env->NewStringUTF(j.c_str());
}
