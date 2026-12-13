# Zero-ADB Dual-Transport (USB-NCM/RNDIS + LAN Fallback) & Full `darklord` Control API Plan

> **Goal:** Eliminate runtime dependency on `adbd` / `adb.exe` / USB Debugging on SM-G965N (`star2lte`) so `adbd` can be genuinely stopped (`adb_enabled=0`, `development_settings_enabled=0`, zero USB ADB interface `0xFF/0x42/0x01`), while controlling the fleet natively via `darklord` over **USB (primary, NCM/RNDIS with gateway-less per-device `/30` DHCP)** + **LAN/Wi-Fi (automatic fallback)**, plus exposing the Developer Options hide toggle cleanly in host UI.

## Architecture Overview

1. **Dual-Transport Control Plane (`darklord` TCP `:41935` + Authenticated UDP Discovery `:41936`)**
   - **Primary — USB-NCM / RNDIS (Zero Driver on Windows 10/11, Zero ADB):**
     - Kernel already compiles `CONFIG_USB_CONFIGFS_NCM=y` & `CONFIG_USB_CONFIGFS_RNDIS=y` and `init.samsungexynos9810.usb.rc` already wires `sys.usb.config=ncm` and `sys.usb.config=rndis`.
     - Deterministic `/30` subnet derived from `SHA-256(ro.boot.serialno)` -> `10.99.<hi>.<lo>/30` (phone `.1`, host `.2`, supporting ~16k concurrent USB phones with zero IP collision).
     - Tiny gateway-less RFC 2131 DHCP responder embedded in `darklord` bound to `ncm0`/`rndis0` (offers `.2` with subnet mask `255.255.255.252`, **no Option 3 Router, no Option 6 DNS** so Windows obtains a link in < 0.5 s and never alters PC internet routing).
   - **Fallback — LAN / Wi-Fi (`wlan0`):**
     - `darklord` binds TCP `:41935` on `0.0.0.0` (HMAC-SHA256 challenge-response mandatory on every connection, constant-time compare, per-IP rate-limiting & lockout after failed HMAC attempts) and listens on UDP `:41936` for HMAC-signed discovery probes (`DARKLOR_PROBE <nonce> <hmac>`) — never answers unauthenticated probes so passive LAN scanners see nothing.
     - Existing `tproxy_manager.cpp` already bypasses `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `169.254.0.0/16`, and only marks `uid 10000-99999`, so fail-closed SOCKS5 TPROXY never breaks USB or LAN control.
   - **Emergency ADB Recovery Switch:**
     - `SET_ADB_MODE` RPC (`off` default / `on` temporary maintenance) + physical recovery fallback; default boot runs `persist.sys.usb.config=ncm` with `adbd` stopped and `development_settings_enabled=0` for real.

2. **Full Zero-ADB `darklord` RPC Commands (Eliminating Remaining `adb` Calls)**
   - `LIST_PACKAGES` (`scope=third_party|all`) -> returns package list JSON without `adb shell pm`.
   - `INSTALL_APK` (streaming binary payload -> `/cache/darklor/tmp.apk` -> `pm install -r` -> unlink).
   - `UNINSTALL_PACKAGE` / `WIPE_PACKAGE` (single or batch direct calls).
   - `PUSH_FILE` (streaming binary payload -> `/sdcard/Download/<sanitized_name>` with path traversal rejection).
   - `INPUT_TEXT` (direct `cmd input` / `ADB_INPUT_B64` broadcast) & `OPEN_URL` (`am start -a android.intent.action.VIEW`).
   - `REBOOT` (clean `sys.powerctl=reboot` / recovery).
   - `START_SCREEN_STREAM` -> spawns embedded `scrcpy-server.jar` forwarding raw H.264 + touch control directly over an authenticated `darklord` TCP stream to `DarkLor.Scrcpy` (`ScrcpyDeviceSession`) with zero `adb forward`.
   - `GET_DEVICE_INFO` -> includes transport type (`usb-ncm` / `lan` / `adb`), IP, `ro.boot.serialno`, active profile, `keybox_present`, `pif_present`, `proxy_active`, `adbd_running`.

3. **Host `.NET 10` Transport Abstraction (`IDarkLorTransport`)**
   - Unify `HostServices` / `DeviceBackend` / `DeviceManager` behind `IDarkLorDeviceTransport` with three providers ordered by priority:
     1. `UsbNetTransport` (scans local `10.99.x.x/30` NCM/RNDIS interfaces + UDP authenticated probe -> direct TCP `:41935`)
     2. `LanTransport` (HMAC-signed UDP broadcast/unicast `:41936` on LAN subnets -> direct TCP `:41935`)
     3. `AdbLegacyTransport` (optional fallback for older ROM builds or recovery)
   - `DeviceFleetPanel` adds a live `Transport` indicator (`USB-Direct` / `LAN` / `ADB`) and exposes `Ẩn Developer Options` checkbox in `Phone Settings` wired to `ID_HIDE_DEV_OPTIONS` / `ID_HIDE_ADB` (default checked) and `DarkLorSettingsHooks.java`.

## Phased Rollout & Verification

- **Phase 1 (Daemon Multi-Listener + New RPCs + Unit Tests):**
  - Refactor `main.cpp` `Serve()` to run `poll()`/threads across `/dev/socket/darklord` (optional), TCP `0.0.0.0:41935`, and authenticated UDP `:41936`.
  - Implement `LIST_PACKAGES`, `INSTALL_APK`, `PUSH_FILE`, `INPUT_TEXT`, `OPEN_URL`, `REBOOT`, `SET_ADB_MODE` in `rpc_protocol.cpp` + CTest suite (`test_daemon_ops`).
- **Phase 2 (USB-NCM/RNDIS ConfigFS + Gateway-less DHCP Responder):**
  - Add minimal `usb_net_ctl.cpp` (interface bring-up + deterministic `/30` + RFC 2131 gateway-less DHCP responder + CTest unit tests).
  - Update `init.darklor.rc` & `0001-darklor-usb-pinned-serial-and-init.patch` for `ncm` boot mode with `adbd` stopped by default (plus `SET_ADB_MODE` override).
- **Phase 3 (Host Dual-Transport Discovery & UI Integration):**
  - Implement `DirectTcpTransport` + `UdpDiscoveryScanner` in `DarkLor.Core`, automatic USB -> LAN failover in `DeviceManager`, `Transport` badge in `DeviceFleetPanel`, and `Ẩn Developer Options` toggle in `DevicesChangeTab` + `DarkLorSettingsHooks.java`.
  - Add xUnit integration tests covering USB direct, LAN fallback, failover on unplug, and unauthenticated probe rejection.
- **Phase 4 (Direct Screen Mirroring Without ADB + Live SM-G965N Verification):**
  - Wire `START_SCREEN_STREAM` into `DarkLor.Scrcpy` so `Remote Device` works with `adbd` completely stopped.
  - Flash SM-G965N, verify `getprop init.svc.adbd` == `stopped`, `settings get global adb_enabled` == `0`, `development_settings_enabled` == `0`, verify full Change/Proxy/PackageManager/APK/Push/Scrcpy over USB-Direct AND over Wi-Fi LAN after unplugging USB cable.
