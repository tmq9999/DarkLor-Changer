# DarkLor daemon RPC v1

## Transport

The Windows host reaches `darklord` over an ADB local-filesystem forward:

```text
adb -s <hardware_serial> forward tcp:<local_port> localfilesystem:/dev/socket/darklord
```

`/dev/socket/darklord` is `0660 root:shell`. SELinux permits `connectto` only from `adbd`; the daemon also requires `SO_PEERCRED` UID `0` or `2000` before any command is processed.

## Frame format

Every request and response uses a fixed four-byte network-order header followed by a UTF-8 JSON envelope and an optional raw binary body:

```text
uint32_be json_header_len
uint8[json_header_len] json_header
uint8[stream_bytes] raw_stream
```

Request header fields:

| Field | Type | Required | Description |
|---|---|---:|---|
| `id` | string | yes | UUID or monotonically unique request ID |
| `cmd` | string | yes | one of the commands below |
| `payload` | object | no | command-specific JSON payload |
| `stream_bytes` | integer | no | exact number of bytes that follow the JSON header |

Response header fields:

| Field | Type | Required | Description |
|---|---|---:|---|
| `id` | string | yes | echoed request ID |
| `ok` | boolean | yes | command result |
| `error_code` | string | no | stable machine error code when `ok=false` |
| `data` | object | no | command-specific result |
| `stream_bytes` | integer | no | exact number of response bytes that follow |

Limits: `json_header_len <= 1 MiB`, `stream_bytes <= 8 GiB`, all invalid frames fail closed with `ERR_BAD_FRAME`.

## Authentication

1. Client sends `AUTH_CHALLENGE` with an empty payload.
2. Daemon replies `{ "nonce": "<64 lowercase hex>" }` where nonce is 32 bytes from `getrandom(2)` and is valid for one connection and one verification attempt only.
3. Client sends `AUTH_VERIFY` with `{ "hmac": "<64 lowercase hex>" }`, where `hmac = HMAC-SHA256(DARKLOR_AUTH_SECRET, nonce_hex_ascii)`.
4. Daemon compares using constant-time byte comparison, burns the nonce whether verification passes or fails, and only then accepts all non-auth commands.

Errors: `ERR_UNAUTHORIZED`, `ERR_AUTH_FAILED`, `ERR_AUTH_REPLAY`, `ERR_PEER_REJECTED`, `ERR_BAD_COMMAND`, `ERR_BAD_PAYLOAD`, `ERR_BAD_STATE`, `ERR_IO`, `ERR_UNSUPPORTED`.

## Commands

### `AUTH_CHALLENGE`

Request payload: `{}`.
Response data: `{ "nonce": "64-hex" }`.

### `AUTH_VERIFY`

Request payload: `{ "hmac": "64-hex" }`.
Response data: `{ "authenticated": true }`.

### `STATUS`

Response data:

```json
{
  "daemon": "darklord",
  "version": 1,
  "profile_loaded": true,
  "profile_id": "uuid",
  "proxy_active": false,
  "fail_closed_armed": true,
  "keybox_present": false,
  "pif_present": false,
  "uptime_ms": 1234
}
```

### `SET_PROFILE`

Writes `/cache/darklor/profile.json` and `/cache/darklor/profile.kv` atomically. The profile must satisfy `profile-v1.schema.json`.

Payload: `{ "profile": { ...ProfileV1... } }`
Response: `{ "written": ["profile.json", "profile.kv"], "sha256": "64-hex" }`

### `WIPE_CLEAN`

Payload:

```json
{
  "mode": "standard",
  "wipe_packages": ["com.example.app"],
  "uninstall_packages": ["com.example.remove"],
  "exempt_packages": ["com.android.adbkeyboard", "com.darklor.audit"],
  "wipe_sdcard_dotfiles": true,
  "wipe_sdcard_all": false
}
```

`mode` is `standard` or `factory_reset`. Standard mode clears GMS/GSF/Vending/WebView state, selected third-party data, Keystore2 `/data/misc/keystore/persistent.sqlite*`, account/sync/statistics state, SSAID state, MediaStore DB, and tracking dotfiles. Factory reset additionally wipes every non-exempt third-party app and `/sdcard`. `/mnt/vendor/efs`, `/mnt/vendor/cpefs`, `/system`, and `/vendor` are forbidden targets.

Response: `{ "planned_actions": ["..."], "requires_reboot": true }`.

### `APPLY_AND_REBOOT`

Payload:

```json
{
  "profile": { "...ProfileV1..." : "..." },
  "wipe_spec": { "mode": "standard" },
  "proxy_action": "replace",
  "proxy_spec": {
    "scheme": "socks5",
    "host": "203.0.113.10",
    "port": 1080,
    "user": "optional",
    "pass": "optional",
    "fail_closed": true
  }
}
```

`proxy_action` is `keep`, `clear`, or `replace`. Execution order is strict: validate profile, atomically write profile files, apply proxy config, execute wipe plan, persist timezone/locale, `sync`, then `sys.powerctl=reboot`.

Response: `{ "rebooting": true }`.

### `HOT_UPDATE_SIM`

Payload: `{ "telephony": { "...telephony section..." : "..." } }`
Response: `{ "applied": true }`

### `HOT_UPDATE_LOCATION`

Payload: `{ "location": { "...location section..." : "..." } }`
Response: `{ "applied": true }`

### `SET_PROXY`

Payload contains the same `proxy_spec` object as `APPLY_AND_REBOOT`. `scheme` is `socks5` or `http`. The daemon writes `/cache/darklor/proxy.conf`, starts `hev-socks5-tproxy`, installs TPROXY mangle rules for `UID >= 10000`, bypasses loopback/LAN, and only then removes `DARKLOR_FAILCLOSED` DROP rules.

Response: `{ "active": true, "local_port": 12345 }`.

### `CLEAR_PROXY`

Disables TPROXY and removes proxy config. If `fail_closed` remains armed, app traffic stays blocked rather than leaking direct.

Response: `{ "active": false, "fail_closed_armed": true }`.

### `SET_KEYBOX`

Payload: `{}` plus `stream_bytes` containing XML keybox bytes, or `{ "keybox_xml": "base64" }` for small payloads.

Response: `{ "installed": true, "certificates": 3 }`.

### `SET_PIF`

Payload: `{ "pif": { "brand": "...", "model": "...", "fingerprint": "...", "security_patch": "YYYY-MM-DD" } }`
Response: `{ "installed": true }`.

### `SET_BATTERY`

Payload: `{ "battery": { "...battery section..." : "..." } }`
Response: `{ "applied": true }`.

### `BACKUP_STREAM`

Payload:

```json
{
  "packages": ["com.example.app"],
  "include_gms": true,
  "include_keystore2": true,
  "include_profile": true,
  "include_sdcard": false,
  "compression": "zstd"
}
```

Response header returns `stream_bytes` and a `tar+zstd` `darklor-v1` archive stream. The archive contains a first entry `MANIFEST.json` with `format="darklor-v1"`, archive `created_utc`, device serial, profile ID, package list, Keystore2 DB paths, and per-entry SELinux/UID metadata.

### `RESTORE_STREAM`

Request streams a `darklor-v1` `tar+zstd` archive. The daemon validates `MANIFEST.json` before touching `/data`, restores package state, restores `/data/misc/keystore/persistent.sqlite*`, restores `/cache/darklor/profile.{json,kv}`, runs `restorecon -RF`, then reboots.

Response: `{ "restored": true, "rebooting": true }`.

### `RUN_SELF_AUDIT`

Runs `am broadcast -n com.darklor.audit/.AuditReceiver` as the unprivileged audit package and returns the emitted `AuditReportV1` JSON.

Response: `{ "audit": { "...AuditReportV1..." : "..." } }`.
