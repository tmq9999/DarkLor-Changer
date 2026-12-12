#pragma once

namespace darklor {

// Reads /cache/darklor/profile.kv, builds the kernel darklor_kstate_uapi and
// pushes it into /dev/darklor_ctl via DARKLOR_IOC_SET_STATE. Returns true when
// the kernel state is now live. Runs once at boot as `darklord --early-init`.
bool PushKernelStateFromProfile(const char* kv_path, const char* ctl_path);
// Returns "ok" or the failing stage: open_kv/read_kv/parse_kv/open_ctl/ioctl.
const char* PushKernelStateDiagnose(const char* kv_path, const char* ctl_path);

}  // namespace darklor
