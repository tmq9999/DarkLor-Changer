#!/usr/bin/env python3
"""
DarkLor Phase 0 / Beta-1 Deep Adversarial Leak Scanner & 4-Layer Consistency Gate.

Connects directly to darklord over USB-Direct / LAN TCP (:41935) using mutual-HMAC
auth (or explicit --host / --from-json), invokes RUN_SELF_AUDIT on the real device
(com.darklor.audit, unprivileged app UID >= 10000), inspects all 25 hardened surfaces
with target-brand & target-SoC/GPU awareness, parses live AndroidKeyStore EC + RSA
attestation chains (KeyDescription OID 1.3.6.1.4.1.11129.2.1.17), verifies chains with
openssl, and enforces 4-layer cross-consistency.
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import hmac
import json
import os
import re
import secrets
import shutil
import socket
import struct
import subprocess
import sys
import tempfile
from pathlib import Path
from typing import Any

DEFAULT_TCP_PORT = 41935
DEFAULT_UDP_PORT = 41936

# Unconditional S9+ / Exynos 9810 / Mongoose M3 / LineageOS / DarkLor leak signatures.
# None of these may EVER appear on any modern (2022-2026) target profile, including
# modern Samsung Galaxy S23/S24/S25/A54/A55 or Mali-based Pixel/MediaTek targets.
ALWAYS_BLACKLIST_RE = re.compile(
    r"(exynos\s*9810|exynos9810|universal9810|samsungexynos9810|exynos_cpufreq|"
    r"star2|g965|g960|crownlte|shannon360|slsi_platform|odin_download|"
    r"snapqb|semco|warranty_bit|rfcal_date|ro\.boot\.em\.model|ro\.boot\.em\.did|ap_serial|dram_info|"
    r"lineage|seedvault|protonaosp|calyxos|mali-g72\b|"
    r"darklor|test-keys|unofficial|mdfpp|max86915|lsm6dsl|ak09916|lps22hd|tmd4906|"
    r"klucg4j1ed|11120000\.ufs|wink_key|adbkeyboard|"
    r"4\.9\.118|-dirty|\b0x53\b)",
    re.IGNORECASE,
)

# Backwards-compatible alias for external callers expecting full S9+/non-Samsung regex.
BLACKLIST_RE = re.compile(
    r"(samsung|exynos|9810|star2|g965|g960|shannon360|slsi_platform|odin_download|"
    r"snapqb|semco|warranty_bit|rfcal_date|ro\.boot\.em\.model|ro\.boot\.em\.did|ap_serial|dram_info|"
    r"lineage|seedvault|protonaosp|calyxos|mali|"
    r"darklor|test-keys|unofficial|mdfpp|universal9810|max86915|lsm6dsl|ak09916|lps22hd|tmd4906|"
    r"klucg4j1ed|11120000\.ufs|sec_touchscreen|wink_key|adbkeyboard|4\.9\.118|-dirty|0x53)",
    re.IGNORECASE,
)

PIXEL_64BIT_ONLY_DEVICES = {
    "panther", "cheetah", "lynx", "felix", "tangorpro",
    "shiba", "husky", "akita",
    "tokay", "caiman", "komodo", "comet", "tegu",
    "frankel", "blazer", "mustang", "rango",
}

FORBIDDEN_NET_IFACES = {"rndis0", "ncm0", "usb0", "tun0"}
FORBIDDEN_EXPOSED_PORTS = {41935, 41936, 12345, 5555, 27015}
MUST_BE_ENOENT_VFS_PATHS = (
    "/cache/darklor",
    "/cache/darklor/profile.kv",
    "/cache/darklor/keybox.xml",
    "/cache/darklor/pif.json",
    "/dev/darklor_ctl",
    "/dev/socket/darklord",
    "/sys/class/misc/darklor_ctl",
    "/sys/kernel/gpu",
    "/sys/kernel/gpu/gpu_model",
)
MUST_NOT_READ_SYSTEM_PATHS = (
    "/system/etc/init/init.darklor.rc",
    "/system/bin/darklor_scrcpy.sh",
    "/system/bin/darklor_boot_screen.sh",
    "/sys/class/net/rndis0",
    "/sys/class/net/ncm0",
)

# OID 1.3.6.1.4.1.11129.2.1.17 (Android Key Attestation KeyDescription)
ATTEST_EXT_OID_DER = bytes.fromhex("060a2b06010401d679020111")


def load_secret(secret_arg: str | None, config_path: Path) -> str:
    if secret_arg:
        return secret_arg.strip()
    env_val = os.environ.get("DARKLOR_AUTH_SECRET", "").strip()
    if env_val:
        return env_val
    if config_path.is_file():
        data = json.loads(config_path.read_text(encoding="utf-8"))
        for key in ("DARKLOR_AUTH_SECRET", "AuthSecretHex"):
            val = str(data.get(key, "")).strip()
            if val:
                return val
    raise RuntimeError(f"DARKLOR_AUTH_SECRET not found in env or {config_path}")


def hmac_hex(secret_hex: str, msg: str) -> str:
    key = bytes.fromhex(secret_hex)
    return hmac.new(key, msg.encode("ascii"), hashlib.sha256).hexdigest().lower()


def _is_usb_direct_peer_ip(ip: str) -> bool:
    try:
        parts = [int(x) for x in ip.split(".")]
    except ValueError:
        return False
    if len(parts) != 4:
        return False
    return parts[0] == 10 or (parts[0] == 172 and 16 <= parts[1] <= 31)


def discover_host(secret_hex: str, timeout: float = 2.5) -> tuple[str, int, dict[str, Any]]:
    nonce = secrets.token_hex(16)
    probe = f"DARKLOR_PROBE|{nonce}|{hmac_hex(secret_hex, 'probe:' + nonce)}".encode("ascii")

    targets: list[str] = ["255.255.255.255"]
    # Probe any local /30 USB-Direct peer (4k+2 host -> 4k+1 device & 4k+3 directed broadcast),
    # covering both legacy 10.99.x.x and randomized per-boot 10.x.y.z / 172.[16..31].y.z /30 subnets.
    try:
        for info in socket.getaddrinfo(socket.gethostname(), None, socket.AF_INET):
            ip = info[4][0]
            parts = [int(x) for x in ip.split(".")]
            if len(parts) == 4 and _is_usb_direct_peer_ip(ip) and (parts[3] % 4) == 2:
                targets.insert(0, f"{parts[0]}.{parts[1]}.{parts[2]}.{parts[3] + 1}")
                targets.insert(0, f"{parts[0]}.{parts[1]}.{parts[2]}.{parts[3] - 1}")
    except OSError:
        pass

    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
    sock.settimeout(0.35)
    try:
        for t in dict.fromkeys(targets):
            try:
                sock.sendto(probe, (t, DEFAULT_UDP_PORT))
            except OSError:
                pass
        best: tuple[int, str, int, dict[str, Any]] | None = None
        import time
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            try:
                raw, addr = sock.recvfrom(4096)
            except socket.timeout:
                continue
            except OSError:
                break
            try:
                obj = json.loads(raw.decode("utf-8"))
            except Exception:
                continue
            serial = str(obj.get("serial", ""))
            if obj.get("nonce") != nonce:
                continue
            expected = hmac_hex(secret_hex, f"reply:{nonce}:{serial}")
            if not hmac.compare_digest(expected, str(obj.get("hmac", "")).lower()):
                continue
            host = addr[0]
            port = int(obj.get("tcp_port", DEFAULT_TCP_PORT))
            prio = 0 if (_is_usb_direct_peer_ip(host) and (int(host.split(".")[3]) % 4) == 1) else 1
            if best is None or prio < best[0]:
                best = (prio, host, port, obj)
                if prio == 0:
                    break
        if best is None:
            raise RuntimeError("No darklord device responded to UDP discovery")
        return best[1], best[2], best[3]
    finally:
        sock.close()


class DarkLorTcpClient:
    def __init__(self, host: str, port: int, secret_hex: str, timeout: float = 30.0) -> None:
        self._sock = socket.create_connection((host, port), timeout=timeout)
        self._sock.settimeout(timeout)
        self._secret = secret_hex
        self._seq = 0
        self._authenticate()

    def _recv_exact(self, n: int) -> bytes:
        chunks = bytearray()
        while len(chunks) < n:
            part = self._sock.recv(n - len(chunks))
            if not part:
                raise EOFError("darklord socket closed unexpectedly")
            chunks.extend(part)
        return bytes(chunks)

    def _send(self, cmd: str, payload: dict[str, str] | None = None, stream: bytes = b"") -> dict[str, Any]:
        self._seq += 1
        hdr_obj = {
            "id": f"gate-{self._seq}",
            "cmd": cmd,
            "payload": payload or {},
            "stream_bytes": len(stream),
        }
        hdr_bytes = json.dumps(hdr_obj, separators=(",", ":")).encode("utf-8")
        self._sock.sendall(struct.pack(">I", len(hdr_bytes)) + hdr_bytes + stream)
        resp_len = struct.unpack(">I", self._recv_exact(4))[0]
        if resp_len == 0 or resp_len > 1024 * 1024:
            raise ValueError(f"Invalid RPC response frame length: {resp_len}")
        resp = json.loads(self._recv_exact(resp_len).decode("utf-8"))
        stream_bytes = int(resp.get("stream_bytes", 0))
        if stream_bytes > 0:
            self._recv_exact(stream_bytes)
        return resp

    def _authenticate(self) -> None:
        ch = self._send("AUTH_CHALLENGE")
        if not ch.get("ok"):
            raise RuntimeError(f"AUTH_CHALLENGE failed: {ch}")
        nonce = ch["data"]["nonce"]
        ver = self._send("AUTH_VERIFY", {"hmac": hmac_hex(self._secret, nonce)})
        if not ver.get("ok"):
            raise RuntimeError(f"AUTH_VERIFY failed: {ver}")

    def status(self) -> dict[str, str]:
        r = self._send("STATUS")
        if not r.get("ok"):
            raise RuntimeError(f"STATUS failed: {r}")
        return dict(r.get("data", {}))

    def self_audit(self) -> dict[str, Any]:
        r = self._send("RUN_SELF_AUDIT")
        if not r.get("ok"):
            raise RuntimeError(f"RUN_SELF_AUDIT failed: {r}")
        raw = r["data"]["audit"]
        return json.loads(raw)

    def install_apk(self, apk_path: Path) -> str:
        raw = apk_path.read_bytes()
        r = self._send("INSTALL_APK", {}, raw)
        if not r.get("ok"):
            raise RuntimeError(f"INSTALL_APK failed: {r}")
        return str(r.get("data", {}).get("output", "Success")).strip()

    def close(self) -> None:
        try:
            self._sock.close()
        except OSError:
            pass


# --- Minimal ASN.1 DER parser for X.509 KeyDescription (1.3.6.1.4.1.11129.2.1.17) ---

def _der_read_tlv(buf: bytes, pos: int) -> tuple[int, int, bytes, int]:
    if pos >= len(buf):
        raise ValueError("DER EOF")
    tag_byte = buf[pos]
    pos += 1
    tag_class = (tag_byte >> 6) & 0x03
    tag_num = tag_byte & 0x1F
    if tag_num == 0x1F:
        tag_num = 0
        while True:
            b = buf[pos]
            pos += 1
            tag_num = (tag_num << 7) | (b & 0x7F)
            if (b & 0x80) == 0:
                break
    lb = buf[pos]
    pos += 1
    if (lb & 0x80) == 0:
        length = lb
    else:
        nbytes = lb & 0x7F
        length = int.from_bytes(buf[pos : pos + nbytes], "big")
        pos += nbytes
    val = buf[pos : pos + length]
    return tag_class, tag_num, val, pos + length


def _der_children(buf: bytes) -> list[tuple[int, int, bytes]]:
    out: list[tuple[int, int, bytes]] = []
    pos = 0
    while pos < len(buf):
        tc, tn, val, pos = _der_read_tlv(buf, pos)
        out.append((tc, tn, val))
    return out


def _der_int(val: bytes) -> int:
    return int.from_bytes(val, "big", signed=True)


def parse_key_description_from_leaf_der(leaf_der: bytes) -> dict[str, Any]:
    idx = leaf_der.find(ATTEST_EXT_OID_DER)
    if idx < 0:
        return {"present": False, "error": "OID 1.3.6.1.4.1.11129.2.1.17 not found in leaf cert"}
    pos = idx + len(ATTEST_EXT_OID_DER)
    # Optional critical BOOLEAN before OCTET STRING extnValue
    tc, tn, val, pos = _der_read_tlv(leaf_der, pos)
    if tc == 0 and tn == 1:  # BOOLEAN critical
        tc, tn, val, pos = _der_read_tlv(leaf_der, pos)
    if not (tc == 0 and tn == 4):
        return {"present": False, "error": f"Expected OCTET STRING extnValue, got class={tc} tag={tn}"}

    # extnValue wraps KeyDescription SEQUENCE
    _, _, kd_seq, _ = _der_read_tlv(val, 0)
    elems = _der_children(kd_seq)
    if len(elems) < 8:
        return {"present": False, "error": f"KeyDescription has {len(elems)} fields (<8)"}

    info: dict[str, Any] = {
        "present": True,
        "attestationVersion": _der_int(elems[0][2]),
        "attestationSecurityLevel": _der_int(elems[1][2]),
        "keyMasterVersion": _der_int(elems[2][2]),
        "keyMasterSecurityLevel": _der_int(elems[3][2]),
        "challenge_utf8": elems[4][2].decode("utf-8", errors="replace"),
        "swEnforcedTags": [],
        "teeEnforcedTags": [],
    }

    id_tag_map = {
        710: "attestationBrand",
        711: "attestationDevice",
        712: "attestationProduct",
        713: "attestationSerial",
        714: "attestationImei",
        715: "attestationMeid",
        716: "attestationManufacturer",
        717: "attestationModel",
        723: "attestationSecondImei",
    }

    def parse_auth_list(seq_bytes: bytes, tag_list_key: str) -> None:
        for tc2, tn2, cval in _der_children(seq_bytes):
            if tc2 != 2:  # context-specific
                continue
            info[tag_list_key].append(tn2)
            if tn2 == 704:  # rootOfTrust SEQUENCE
                _, _, rot_seq, _ = _der_read_tlv(cval, 0)
                rot = _der_children(rot_seq)
                rot_obj: dict[str, Any] = {}
                if len(rot) >= 1:
                    rot_obj["verifiedBootKey_hex"] = rot[0][2].hex()
                if len(rot) >= 2:
                    rot_obj["deviceLocked"] = (rot[1][2] != b"\x00")
                if len(rot) >= 3:
                    rot_obj["verifiedBootState"] = _der_int(rot[2][2])
                if len(rot) >= 4:
                    rot_obj["verifiedBootHash_hex"] = rot[3][2].hex()
                info["rootOfTrust"] = rot_obj
            elif tn2 in (705, 706, 718, 719, 702):
                _, _, ival, _ = _der_read_tlv(cval, 0)
                name_map = {
                    702: "origin",
                    705: "osVersion",
                    706: "osPatchLevel",
                    718: "vendorPatchLevel",
                    719: "bootPatchLevel",
                }
                info[name_map[tn2]] = _der_int(ival)
            elif tn2 in id_tag_map:
                _, _, sval, _ = _der_read_tlv(cval, 0)
                info[id_tag_map[tn2]] = sval.decode("utf-8", errors="replace")
            elif tn2 == 709:
                info["has_attestationApplicationId"] = True

    parse_auth_list(elems[6][2], "swEnforcedTags")
    parse_auth_list(elems[7][2], "teeEnforcedTags")
    return info


def find_openssl() -> str | None:
    p = shutil.which("openssl")
    if p:
        return p
    for cand in (
        r"C:\Program Files\Git\usr\bin\openssl.exe",
        r"C:\Program Files\Git\mingw64\bin\openssl.exe",
    ):
        if Path(cand).is_file():
            return cand
    return None


def verify_cert_chain_openssl(chain_b64: list[str]) -> tuple[bool, str]:
    openssl = find_openssl()
    if not openssl:
        return False, "openssl binary not found"
    if len(chain_b64) < 2:
        return False, f"chain too short ({len(chain_b64)})"

    def to_pem(der: bytes) -> str:
        b64 = base64.b64encode(der).decode("ascii")
        lines = [b64[i : i + 64] for i in range(0, len(b64), 64)]
        return "-----BEGIN CERTIFICATE-----\n" + "\n".join(lines) + "\n-----END CERTIFICATE-----\n"

    ders = [base64.b64decode(x) for x in chain_b64]
    with tempfile.TemporaryDirectory() as td:
        leaf_p = Path(td) / "leaf.pem"
        root_p = Path(td) / "root.pem"
        untrusted_p = Path(td) / "inter.pem"
        leaf_p.write_text(to_pem(ders[0]), encoding="utf-8")
        root_p.write_text(to_pem(ders[-1]), encoding="utf-8")
        cmd = [openssl, "verify", "-CAfile", str(root_p)]
        if len(ders) > 2:
            untrusted_p.write_text("".join(to_pem(d) for d in ders[1:-1]), encoding="utf-8")
            cmd += ["-untrusted", str(untrusted_p)]
        cmd.append(str(leaf_p))
        proc = subprocess.run(cmd, capture_output=True, text=True, timeout=15)
        out = (proc.stdout + proc.stderr).strip()
        return (proc.returncode == 0 and ": OK" in out), out


def _detect_target_profile_traits(audit: dict[str, Any]) -> dict[str, Any]:
    props = audit.get("properties") or {}
    all_props = audit.get("all_props") or {}
    vb = audit.get("verified_boot_props") or {}
    gfx = audit.get("native_gfx_drm") or {}
    kernel = audit.get("kernel") or {}
    soc0 = kernel.get("soc0") or {}

    brand = str(
        (props.get("vendor") or {}).get("brand")
        or all_props.get("ro.product.brand")
        or ""
    ).strip().lower()
    device = str(
        (props.get("product") or {}).get("device")
        or all_props.get("ro.product.device")
        or ""
    ).strip().lower()
    soc_blob = " ".join(
        str(x)
        for x in (
            all_props.get("ro.soc.model", ""),
            all_props.get("ro.soc.manufacturer", ""),
            vb.get("ro.soc.model", ""),
            vb.get("ro.board.platform", ""),
            soc0.get("family", ""),
            soc0.get("machine", ""),
        )
    ).lower()
    gpu_blob = " ".join(
        str(x)
        for x in (
            gfx.get("gl_vendor", ""),
            gfx.get("gl_renderer", ""),
            gfx.get("vk_device_name", ""),
            all_props.get("ro.hardware.egl", ""),
            vb.get("ro.hardware.egl", ""),
        )
    ).lower()

    is_samsung_brand = brand == "samsung"
    # Modern Exynos (e.g., A54 Exynos 1380 / A55 Exynos 1480 / S24 Exynos 2400) — never 9810!
    is_modern_exynos_soc = (
        is_samsung_brand
        and ("exynos" in soc_blob or "s5e" in soc_blob)
        and "9810" not in soc_blob
    )
    is_qualcomm_gpu = ("adreno" in gpu_blob) or ("qualcomm" in gpu_blob)
    is_powervr_gpu = ("powervr" in gpu_blob) or ("imagination" in gpu_blob)
    is_xclipse_gpu = "xclipse" in gpu_blob
    is_modern_mali_gpu = (
        not is_qualcomm_gpu
        and not is_powervr_gpu
        and not is_xclipse_gpu
        and (
            bool(re.search(r"mali-g(1\b|68\b|61\d|78\b|71\d|720\b|92\d)", gpu_blob))
            or "immortalis" in gpu_blob
        )
    )
    return {
        "brand": brand,
        "device": device,
        "is_samsung_brand": is_samsung_brand,
        "is_modern_exynos_soc": is_modern_exynos_soc,
        "is_qualcomm_gpu": is_qualcomm_gpu,
        "is_powervr_gpu": is_powervr_gpu,
        "is_modern_mali_gpu": is_modern_mali_gpu,
    }


def _build_target_blacklist_re(traits: dict[str, Any]) -> re.Pattern[str]:
    extra: list[str] = []
    if not traits["is_samsung_brand"]:
        extra.append(r"samsung")
        extra.append(r"sec_touchscreen")
    if not traits["is_modern_exynos_soc"]:
        extra.append(r"exynos")
    if not traits["is_modern_mali_gpu"]:
        extra.append(r"mali")
    if not extra:
        return ALWAYS_BLACKLIST_RE
    combined = ALWAYS_BLACKLIST_RE.pattern[:-1] + "|" + "|".join(extra) + ")"
    return re.compile(combined, re.IGNORECASE)


def evaluate_audit(
    audit: dict[str, Any],
    min_ram_gb: float = 8.0,
    expect_keybox: bool = True,
    min_storage_gb: float = 95.0,
    allow_zygote_os_version: bool = False,
) -> dict[str, Any]:
    failures: dict[str, list[str]] = {}
    info: dict[str, Any] = {}

    def fail(surface: str, msg: str) -> None:
        failures.setdefault(surface, []).append(msg)

    traits = _detect_target_profile_traits(audit)
    bl_re = _build_target_blacklist_re(traits)
    info["target_traits"] = traits

    # 1. all_props blacklist scan
    all_props = audit.get("all_props") or {}
    info["all_props_count"] = len(all_props)
    if not all_props:
        fail("all_props", "all_props missing or empty (DarkLorAudit needs Phase 0.1 upgrade)")
    for k, v in all_props.items():
        if bl_re.search(k) or bl_re.search(str(v)):
            fail("all_props", f"{k}={v}")

    # 2. verified_boot_props & SELinux explicit check
    vb = audit.get("verified_boot_props") or {}
    for k, v in vb.items():
        if bl_re.search(k) or bl_re.search(str(v)):
            fail("verified_boot_props", f"{k}={v}")
    first_api = str(vb.get("ro.product.first_api_level", "")).strip()
    info["first_api_level"] = first_api
    if first_api == "26":
        fail("verified_boot_props", "ro.product.first_api_level leaked stock S9+ value 26")
    vendor_api = str(all_props.get("ro.vendor.api_level", "")).strip()
    if vendor_api == "26":
        fail("all_props", "ro.vendor.api_level=26 leaked stock S9+ value 26")
    kern_ver_prop = str(all_props.get("ro.kernel.version", "")).strip()
    if kern_ver_prop == "4.9":
        fail("all_props", "ro.kernel.version=4.9 leaked stock S9+ kernel 4.9")
    if vb.get("ro.boot.verifiedbootstate") not in ("green",):
        fail("verified_boot_props", f"ro.boot.verifiedbootstate={vb.get('ro.boot.verifiedbootstate')!r} != 'green'")
    if vb.get("ro.boot.flash.locked") not in ("1",):
        fail("verified_boot_props", f"ro.boot.flash.locked={vb.get('ro.boot.flash.locked')!r} != '1'")
    if vb.get("ro.boot.vbmeta.device_state") not in ("locked",):
        fail("verified_boot_props", f"ro.boot.vbmeta.device_state={vb.get('ro.boot.vbmeta.device_state')!r} != 'locked'")

    for src_label, src_map, key_name in (
        ("verified_boot_props", vb, "ro.build.selinux"),
        ("all_props", all_props, "ro.build.selinux"),
        ("framework.build", (audit.get("framework") or {}).get("build") or {}, "selinux_build"),
        ("verified_boot_props", vb, "ro.boot.selinux"),
        ("all_props", all_props, "ro.boot.selinux"),
        ("framework.build", (audit.get("framework") or {}).get("build") or {}, "selinux_boot"),
    ):
        if key_name in src_map:
            selinux_val = str(src_map.get(key_name) or "").strip()
            if src_label == "all_props" or selinux_val != "":
                fail("selinux", f"{src_label}.{key_name}={selinux_val!r} leaked custom-ROM selinux prop")

    # 2b. Child-process exec("getprop") parity check
    exec_gp = audit.get("exec_getprop")
    if isinstance(exec_gp, dict) and exec_gp:
        for lk in (exec_gp.get("leaked_keys") or []):
            fail("exec_getprop", f"getprop leaked: {lk}")
        watched = exec_gp.get("watched") or {}
        for wk, wv in watched.items():
            wv_str = str(wv or "").strip()
            if wv_str and (bl_re.search(str(wk)) or bl_re.search(wv_str)):
                fail("exec_getprop", f"watched {wk}={wv_str}")
        if str(watched.get("ro.product.first_api_level", "")).strip() == "26":
            fail("exec_getprop", "exec getprop ro.product.first_api_level=26")
        for sel_k in ("ro.build.selinux", "ro.boot.selinux"):
            if str(watched.get(sel_k, "")).strip() != "":
                fail("exec_getprop", f"exec getprop {sel_k}={watched.get(sel_k)!r} leaked custom-ROM selinux prop")
        for usb_k in ("sys.usb.config", "sys.usb.state"):
            uv = str(watched.get(usb_k, "")).lower()
            if any(tok in uv for tok in ("adb", "rndis", "ncm")):
                fail("exec_getprop", f"exec getprop {usb_k}={uv!r} leaked USB/ADB gadget")
        if str(watched.get("init.svc.adbd", "")).strip().lower() == "running":
            fail("exec_getprop", "exec getprop init.svc.adbd=running")
        direct_hw = str(exec_gp.get("direct_ro_hardware", "")).strip()
        if direct_hw and bl_re.search(direct_hw):
            fail("exec_getprop", f"direct getprop ro.hardware={direct_hw}")

    # 3. Kernel: uname, sysctl, os.version, proc_version, cmdline, cpuinfo, midr_el1, cpufreq, soc0, meminfo, storage
    kernel = audit.get("kernel") or {}
    fw = audit.get("framework") or {}
    fw_build = fw.get("build") or {}
    uname = kernel.get("uname") or {}
    rel = str(uname.get("release", ""))
    ver = str(uname.get("version", ""))
    pver = str(kernel.get("proc_version", ""))
    cmdline = str(kernel.get("cmdline", ""))
    info["uname_release"] = rel
    if not rel:
        fail("kernel_uname", "uname().release is empty")
    if "-0-g0" in rel or "-0-g0" in pver:
        fail("kernel_uname", f"placeholder -0-g0 found in release={rel!r}")
    for label, txt in (("uname.release", rel), ("uname.version", ver), ("proc_version", pver), ("cmdline", cmdline)):
        if bl_re.search(txt):
            fail("kernel_uname", f"{label} hit blacklist: {txt[:120]}")

    sysctl = kernel.get("sysctl") or {}
    osrel_sysctl = str(sysctl.get("osrelease", "")).strip()
    ver_sysctl = str(sysctl.get("version", "")).strip()
    if osrel_sysctl:
        if bl_re.search(osrel_sysctl):
            fail("kernel_uname", f"sysctl.osrelease hit blacklist: {osrel_sysctl}")
        if rel and osrel_sysctl != rel:
            fail("kernel_uname", f"sysctl.osrelease({osrel_sysctl!r}) != uname.release({rel!r})")
    if ver_sysctl and bl_re.search(ver_sysctl):
        fail("kernel_uname", f"sysctl.version hit blacklist: {ver_sysctl}")

    java_os_ver = str(fw_build.get("os_version", "")).strip()
    if java_os_ver:
        if "-dirty" in java_os_ver.lower():
            fail("kernel_uname", f"System.getProperty('os.version') leaked -dirty: {java_os_ver}")
        elif allow_zygote_os_version and java_os_ver == "4.9.118":
            info["java_os_version_zygote_cached"] = java_os_ver
        else:
            if bl_re.search(java_os_ver):
                fail("kernel_uname", f"System.getProperty('os.version') hit blacklist: {java_os_ver}")
            if rel and java_os_ver != rel:
                fail("kernel_uname", f"System.getProperty('os.version')({java_os_ver!r}) != uname.release({rel!r})")

    cpuinfo = kernel.get("cpuinfo") or {}
    if bl_re.search(str(cpuinfo.get("hardware", ""))):
        fail("kernel_cpuinfo", f"Hardware={cpuinfo.get('hardware')}")
    cores = cpuinfo.get("cores") or []
    info["cpu_core_count"] = len(cores)
    if len(cores) < 8:
        fail("kernel_cpuinfo", f"Expected 8 cores in /proc/cpuinfo, got {len(cores)}")
    for c in cores:
        blob = " ".join(str(c.get(f, "")) for f in ("model_name", "implementer", "part", "features"))
        if bl_re.search(blob):
            fail("kernel_cpuinfo", f"core {c.get('processor')}: impl={c.get('implementer')} part={c.get('part')} model={c.get('model_name')}")
        if str(c.get("part", "")).lower() == "0x002":
            fail("kernel_cpuinfo", f"core {c.get('processor')} leaked Samsung Mongoose M3 part=0x002")

    midr = kernel.get("midr_el1") or {}
    midr_raw = str(midr.get("raw_hex", "")).strip().lower()
    if midr_raw:
        midr_impl = str(midr.get("implementer", "")).strip().lower()
        midr_part = str(midr.get("part", "")).strip().lower()
        if midr_impl == "0x53" or midr_part == "0x002":
            fail("kernel_midr_el1", f"MIDR_EL1 leaked Exynos Mongoose M3: raw={midr_raw} impl={midr_impl} part={midr_part}")

    cpufreq = kernel.get("cpufreq") or []
    if cpufreq:
        max_freqs: set[str] = set()
        for cf in cpufreq:
            drv = str(cf.get("scaling_driver", "")).strip()
            if bl_re.search(drv):
                fail("kernel_cpufreq", f"cpu{cf.get('cpu')} scaling_driver={drv}")
            for fk in ("cpuinfo_max_freq", "scaling_max_freq"):
                fv = str(cf.get(fk, "")).strip()
                if fv:
                    max_freqs.add(fv)
        # Stock S9+ Exynos 9810 exact cluster pair (1794000 kHz little + 2704000/1690000/2886000 kHz M3)
        if "1794000" in max_freqs and (max_freqs & {"1690000", "2704000", "2886000"}):
            fail("kernel_cpufreq", f"cpufreq leaked stock Exynos 9810 cluster frequencies: {sorted(max_freqs)}")

    soc0 = kernel.get("soc0") or {}
    for sk, sv in soc0.items():
        if bl_re.search(str(sv)):
            fail("kernel_soc0", f"soc0/{sk}={sv}")

    meminfo = kernel.get("meminfo") or {}
    mem_kb = int(meminfo.get("mem_total_kb", 0) or 0)
    if mem_kb == 0:
        m = re.search(r"(\d+)", str(meminfo.get("mem_total", "")))
        if m:
            mem_kb = int(m.group(1))
    mem_gb = mem_kb / (1024.0 * 1024.0)
    info["mem_total_gb"] = round(mem_gb, 2)
    if mem_gb < min_ram_gb:
        fail("kernel_meminfo", f"MemTotal={mem_kb} kB ({mem_gb:.2f} GB) < {min_ram_gb:.1f} GB")

    mem_store = fw.get("memory_storage") or {}
    am_mem_bytes = int(mem_store.get("total_mem_bytes", 0) or 0)
    if am_mem_bytes > 0:
        am_mem_gb = am_mem_bytes / (1024.0 ** 3)
        info["am_total_mem_gb"] = round(am_mem_gb, 2)
        if am_mem_gb < min_ram_gb * 0.9:
            fail("framework_memory", f"ActivityManager.totalMem={am_mem_gb:.2f} GiB < {min_ram_gb * 0.9:.1f} GiB")
        if mem_gb > 0 and abs(am_mem_gb - mem_gb) > max(0.75, mem_gb * 0.08):
            fail("framework_memory", f"ActivityManager.totalMem({am_mem_gb:.2f} GiB) != /proc/meminfo({mem_gb:.2f} GiB)")

    kstorage = kernel.get("storage") or {}
    if kstorage:
        sda_model = str(kstorage.get("sda_model", "")).strip()
        sda_vendor = str(kstorage.get("sda_vendor", "")).strip()
        if bl_re.search(sda_model) or bl_re.search(sda_vendor):
            fail("storage", f"sda model={sda_model!r} vendor={sda_vendor!r}")
        if kstorage.get("has_efs_mount"):
            fail("storage", "/proc/mounts exposed Samsung /efs or /cpefs mount")
        if kstorage.get("has_11120000_ufs"):
            fail("storage", "/proc/mounts exposed Exynos 9810 11120000.ufs controller")
        k_statfs_bytes = int(kstorage.get("statfs_data_total_bytes", 0) or 0)
        if k_statfs_bytes > 0 and min_storage_gb > 0:
            k_statfs_gb = k_statfs_bytes / (1000.0 ** 3)
            info["storage_data_gb"] = round(k_statfs_gb, 1)
            if k_statfs_gb < min_storage_gb:
                fail("storage", f"statfs('/data')={k_statfs_gb:.1f} GB < {min_storage_gb:.1f} GB (raw 64GB S9+ leak)")
        j_statfs_bytes = int(mem_store.get("statfs_data_total_bytes", 0) or 0)
        j_ssm_bytes = int(mem_store.get("storage_stats_total_bytes", 0) or 0)
        if j_statfs_bytes > 0 and min_storage_gb > 0 and (j_statfs_bytes / (1000.0 ** 3)) < min_storage_gb:
            fail("storage", f"Java StatFs('/data')={j_statfs_bytes / (1000.0 ** 3):.1f} GB < {min_storage_gb:.1f} GB")
        if j_ssm_bytes > 0 and min_storage_gb > 0 and (j_ssm_bytes / (1000.0 ** 3)) < min_storage_gb:
            fail("storage", f"StorageStatsManager.getTotalBytes={j_ssm_bytes / (1000.0 ** 3):.1f} GB < {min_storage_gb:.1f} GB")

    if kernel.get("proc_misc_darklor_visible"):
        fail("stealth", "/proc/misc exposed darklor_ctl")

    # 4. MediaCodecList & direct createByCodecName probe
    codecs = audit.get("media_codecs") or []
    info["media_codec_count"] = len(codecs)
    if not codecs:
        fail("media_codecs", "media_codecs missing or empty")
    for mc in codecs:
        nm = str(mc.get("name", ""))
        cn = str(mc.get("canonical_name", ""))
        if bl_re.search(nm) or bl_re.search(cn):
            fail("media_codecs", f"name={nm} canonical={cn}")
        if traits["is_qualcomm_gpu"] and (
            nm.lower().startswith(("c2.exynos.", "omx.exynos.", "c2.mtk.", "omx.mtk."))
            or cn.lower().startswith(("c2.exynos.", "omx.exynos.", "c2.mtk.", "omx.mtk."))
        ):
            fail("media_codecs", f"non-Qualcomm codec leaked on Qualcomm target: {nm} ({cn})")

    mc_probe = audit.get("media_codecs_probe") or {}
    if not traits["is_modern_exynos_soc"]:
        if mc_probe.get("omx_exynos_avc_dec_allowed"):
            fail("media_codecs", "MediaCodec.createByCodecName('OMX.Exynos.avc.dec') succeeded on non-Exynos target")
        if mc_probe.get("c2_exynos_h264_dec_allowed"):
            fail("media_codecs", "MediaCodec.createByCodecName('c2.exynos.h264.decoder') succeeded on non-Exynos target")

    # 5. Sensors (completeness + S9+ HRM/part-name leak check even on Samsung S23/S24/S25!)
    sensors = fw.get("sensors") or []
    info["sensor_count"] = len(sensors)
    present_sensor_types: set[int] = set()
    for s in sensors:
        nm = str(s.get("name", ""))
        vd = str(s.get("vendor", ""))
        st = str(s.get("string_type", ""))
        stype = int(s.get("type", 0) or 0)
        present_sensor_types.add(stype)
        if bl_re.search(nm) or bl_re.search(vd) or bl_re.search(st):
            fail("sensors", f"name={nm!r} vendor={vd!r} type={stype}")
        if stype in (21, 65562, 65571) or "heart_rate" in st.lower() or "hrm" in nm.lower():
            fail("sensors", f"S9+ optical HRM sensor leaked: name={nm!r} type={stype} string_type={st!r}")
    if len(sensors) >= 5:
        if 5 not in present_sensor_types:
            fail("sensors", "Sensor.TYPE_LIGHT (5) is missing (TMD4906 must be renamed, never deleted)")
        if 8 not in present_sensor_types:
            fail("sensors", "Sensor.TYPE_PROXIMITY (8) is missing (TMD4906 must be renamed, never deleted)")

    # 6. Packages, System Features, Input Devices & IME
    pkgs = fw.get("visible_packages") or []
    info["visible_package_count"] = len(pkgs)
    for p in pkgs:
        if p == "com.darklor.audit":
            info["self_package_visible"] = True
            continue
        if bl_re.search(str(p)):
            fail("packages", str(p))
    for feat in (fw.get("system_features") or []):
        if bl_re.search(str(feat)):
            fail("system_features", str(feat))

    for iname in (kernel.get("input_device_names") or []):
        if bl_re.search(str(iname)):
            fail("input_ime", f"/proc/bus/input/devices leaked: {iname}")
    fw_input = fw.get("input") or {}
    for idev in (fw_input.get("devices") or []):
        dname = str(idev.get("name", ""))
        if bl_re.search(dname):
            fail("input_ime", f"InputDevice leaked: {dname}")
    for ime_pkg in (fw_input.get("imes") or []):
        if bl_re.search(str(ime_pkg)):
            fail("input_ime", f"InputMethodManager leaked IME: {ime_pkg}")

    # 7. Native GFX (GLES extensions/shader binaries, Vulkan Properties2/driverID/UUIDs) & Widevine DRM
    gfx = audit.get("native_gfx_drm") or {}
    for gk in (
        "gl_vendor", "gl_renderer", "gl_version", "gl_sl_version",
        "vk_vendor_id", "vk_device_name", "vk_driver_name", "vk_driver_info",
    ):
        gv = str(gfx.get(gk, ""))
        if gv and bl_re.search(gv):
            fail("native_gfx_drm", f"{gk}={gv}")

    if not traits["is_modern_mali_gpu"]:
        gl_ext = str(gfx.get("gl_extensions", ""))
        egl_ext = str(gfx.get("egl_extensions", ""))
        if re.search(r"\b(GL_ARM_|GL_MALI_|mali)", gl_ext, re.IGNORECASE):
            fail("native_gfx_drm", "GL_EXTENSIONS leaked ARM/Mali extension on non-Mali GPU")
        if re.search(r"\b(EGL_ARM_|mali)", egl_ext, re.IGNORECASE):
            fail("native_gfx_drm", "EGL_EXTENSIONS leaked ARM/Mali extension on non-Mali GPU")
        indexed_mali = gfx.get("gl_ext_indexed_arm_mali") or []
        if indexed_mali:
            fail("native_gfx_drm", f"glGetStringi(GL_EXTENSIONS) leaked ARM/Mali extensions: {indexed_mali[:5]}")
        bin_fmts = [str(x).lower() for x in (gfx.get("gl_shader_binary_formats") or [])]
        if "0x9650" in bin_fmts:
            fail("native_gfx_drm", "GL_SHADER_BINARY_FORMATS leaked 0x9650 (MALI_SHADER_BINARY_ARM)")
        vk_drv_id = int(gfx.get("vk_driver_id", 0) or 0)
        if vk_drv_id == 2:
            fail("native_gfx_drm", "VkPhysicalDeviceDriverProperties.driverID=2 (VK_DRIVER_ID_ARM_PROPRIETARY) on non-Mali GPU")
        if str(gfx.get("vk_vendor_id", "")).lower() == "0x13b5":
            fail("native_gfx_drm", "Vulkan vendorID=0x13b5 (ARM) on non-Mali GPU")

    for uuid_key in ("vk_pipeline_cache_uuid_hex", "vk_device_uuid_hex", "vk_driver_uuid_hex"):
        uval = str(gfx.get(uuid_key, "")).strip().lower()
        if len(uval) == 32 and uval == ("0" * 32):
            fail("native_gfx_drm", f"{uuid_key} is all zeros")

    wv = gfx.get("widevine")
    if isinstance(wv, dict) and wv:
        if wv.get("error"):
            fail("widevine_drm", f"MediaDrm threw error: {wv.get('error')}")
        wv_hex = str(wv.get("device_unique_id_hex") or gfx.get("widevine_device_unique_id_hex") or "").lower()
        if not wv_hex or wv_hex == ("0" * 64):
            fail("widevine_drm", f"Widevine deviceUniqueId is empty or all-zeros ({wv_hex!r})")

    # 8. Network interfaces, MAC redaction, VFS -ENOENT stealth, Loopback :41935, & Settings
    knet = kernel.get("net") or {}
    for net_key in ("proc_net_dev_ifaces", "if_inet6_ifaces", "route_ifaces"):
        for iface in (knet.get(net_key) or []):
            if str(iface).lower() in FORBIDDEN_NET_IFACES:
                fail("network_stealth", f"{net_key} exposed forbidden interface {iface!r}")
    for port in (knet.get("proc_net_exposed_ports") or []):
        if int(port) in FORBIDDEN_EXPOSED_PORTS:
            fail("network_stealth", f"/proc/net/* exposed management port :{port}")

    fw_net = fw.get("network") or {}
    for iface in (fw_net.get("interfaces") or []):
        if str(iface).lower() in FORBIDDEN_NET_IFACES:
            fail("network_stealth", f"NetworkInterface.getNetworkInterfaces() exposed {iface!r}")

    def _is_valid_uaa_or_redacted_mac(mac_str: str) -> tuple[bool, str]:
        if mac_str in ("02:00:00:00:00:00", "SECURITY_EXCEPTION"):
            return True, ""
        if not re.fullmatch(r"([0-9a-fA-F]{2}:){5}[0-9a-fA-F]{2}", mac_str):
            return False, f"malformed MAC {mac_str!r}"
        if mac_str.lower() == "00:00:00:00:00:00":
            return False, "all-zero MAC"
        b0 = int(mac_str.split(":")[0], 16)
        if (b0 & 0x03) != 0:
            return False, f"non-UAA (LAA/multicast) MAC {mac_str!r} leaked instead of '02:00:00:00:00:00' or OEM UAA OUI"
        return True, ""

    fw_wifi = fw.get("wifi") or {}
    wifi_mac = str(fw_wifi.get("mac_address", "")).strip()
    if wifi_mac:
        ok_mac, mac_err = _is_valid_uaa_or_redacted_mac(wifi_mac)
        if not ok_mac:
            fail("mac_privacy", f"WifiInfo.getMacAddress(): {mac_err}")
        wlan0_mac = str(kernel.get("wlan0_address", "")).strip().lower()
        if (
            ok_mac
            and wifi_mac not in ("02:00:00:00:00:00", "SECURITY_EXCEPTION")
            and wlan0_mac
            and wlan0_mac != "02:00:00:00:00:00"
            and wifi_mac.lower() != wlan0_mac
        ):
            fail("mac_privacy", f"WifiInfo.getMacAddress()({wifi_mac}) != /sys/class/net/wlan0/address({wlan0_mac})")
    fw_bt = fw.get("bluetooth") or {}
    bt_addr = str(fw_bt.get("address", "")).strip()
    if bt_addr:
        ok_bt, bt_err = _is_valid_uaa_or_redacted_mac(bt_addr)
        if not ok_bt:
            fail("mac_privacy", f"BluetoothAdapter.getAddress(): {bt_err}")

    stealth = audit.get("stealth_integrity") or {}
    if stealth.get("adb_enabled_visible") not in ("0", "", None):
        fail("stealth", f"adb_enabled_visible={stealth.get('adb_enabled_visible')}")
    if stealth.get("adb_wifi_enabled_visible") not in ("0", "", None):
        fail("stealth", f"adb_wifi_enabled_visible={stealth.get('adb_wifi_enabled_visible')}")
    if stealth.get("development_settings_visible") not in ("0", "", None):
        fail("stealth", f"development_settings_visible={stealth.get('development_settings_visible')}")
    if stealth.get("transport_vpn"):
        fail("stealth", "transport_vpn=true")
    if stealth.get("su_found"):
        fail("stealth", "su_found=true")
    if stealth.get("can_read_darklor_cache"):
        fail("stealth", "can_read_darklor_cache=true")
    if stealth.get("can_connect_darklord_socket"):
        fail("stealth", "can_connect_darklord_socket=true")
    if stealth.get("tun0_present"):
        fail("stealth", "tun0_present=true")
    if stealth.get("loopback_41935_rpc_accepted"):
        fail("stealth", f"127.0.0.1:41935 accepted RPC from app UID ({stealth.get('loopback_41935_status')})")
    if stealth.get("loopback_12345_tcp_connected"):
        fail("stealth", "127.0.0.1:12345 (TPROXY listener) accepted direct TCP connect from app UID")

    vfs_errno = stealth.get("vfs_errno") or {}
    for vp in MUST_BE_ENOENT_VFS_PATHS:
        entry = vfs_errno.get(vp)
        if isinstance(entry, dict):
            for op in ("stat", "lstat", "open"):
                tag = str(entry.get(op, ""))
                if tag and tag != "ENOENT":
                    fail("vfs_stealth", f"{vp} {op}() returned {tag} instead of ENOENT")
    for sp in MUST_NOT_READ_SYSTEM_PATHS:
        entry = vfs_errno.get(sp)
        if isinstance(entry, dict) and entry.get("open") == "OK":
            fail("vfs_stealth", f"{sp} is readable (open()==OK) from untrusted app UID")

    fw_settings = fw.get("settings") or {}
    if str(fw_settings.get("screen_off_timeout", "")).strip() == "2147483647":
        fail("settings", "Settings.System.SCREEN_OFF_TIMEOUT leaked automation value 2147483647")
    stay_on = str(fw_settings.get("stay_on_while_plugged_in", "")).strip()
    if stay_on and stay_on != "0":
        fail("settings", f"Settings.Global.STAY_ON_WHILE_PLUGGED_IN={stay_on!r} != '0'")
    partner_cid = str(fw_settings.get("partner_client_id", "")).strip()
    if partner_cid and bl_re.search(partner_cid):
        fail("settings", f"partner client_id hit blacklist: {partner_cid}")

    # 8b. Extended Build & Telephony consistency
    if fw_build:
        for bfield in ("user", "host", "http_agent", "soc_manufacturer", "soc_model", "radio_version"):
            bval = str(fw_build.get(bfield, "")).strip()
            if bval and bl_re.search(bval):
                fail("framework_build", f"Build.{bfield} hit blacklist: {bval}")
        btags = str(fw_build.get("tags", "")).strip()
        if btags and btags != "release-keys":
            fail("framework_build", f"Build.TAGS={btags!r} != 'release-keys'")
        btype = str(fw_build.get("type", "")).strip()
        if btype and btype != "user":
            fail("framework_build", f"Build.TYPE={btype!r} != 'user'")
        init_sdk = int(fw_build.get("device_initial_sdk_int", -1) or -1)
        cur_sdk = int(fw_build.get("sdk", 33) or 33)
        if init_sdk == 26:
            fail("framework_build", "Build.VERSION.DEVICE_INITIAL_SDK_INT=26 leaked stock S9+")
        elif init_sdk > cur_sdk > 0:
            fail("framework_build", f"DEVICE_INITIAL_SDK_INT({init_sdk}) > SDK_INT({cur_sdk})")
        if traits["device"] in PIXEL_64BIT_ONLY_DEVICES and "supported_32_bit_abis" in fw_build:
            abis32 = fw_build.get("supported_32_bit_abis") or []
            if abis32:
                fail("framework_build", f"64-bit-only Pixel {traits['device']} leaked SUPPORTED_32_BIT_ABIS={abis32}")

    fw_tel = fw.get("telephony") or {}
    if fw_tel:
        if int(fw_tel.get("sim_state", -1) or -1) == 5 and "default_data_sub_id" in fw_tel:
            if int(fw_tel.get("default_data_sub_id", -1)) == -1:
                fail("telephony", "SubscriptionManager.getDefaultDataSubscriptionId() == -1 while SIM_STATE_READY")

    # 9. On-Device KeyAttestation + 4-Layer Cross-Consistency
    attest = audit.get("attestation") or {}
    prop_vbmeta = str(vb.get("ro.boot.vbmeta.digest", "")).strip().lower()
    prop_patch = str((audit.get("properties") or {}).get("secure", {}).get("patch", "")).strip()
    prop_release = str((audit.get("properties") or {}).get("build", {}).get("release", "")).strip()
    prop_model = str((audit.get("properties") or {}).get("product", {}).get("model", "")).strip()
    info["attestation_summary"] = {}
    if expect_keybox:
        for algo in ("ec", "rsa"):
            entry = attest.get(algo) or {}
            if not entry.get("ok"):
                fail("attestation", f"{algo}: generation failed: {entry.get('error', 'missing')}")
                continue
            chain = entry.get("chain_b64") or []
            ok_v, v_msg = verify_cert_chain_openssl(chain)
            kd = parse_key_description_from_leaf_der(base64.b64decode(chain[0]))
            info["attestation_summary"][algo] = {
                "chain_len": len(chain),
                "openssl_ok": ok_v,
                "openssl_msg": v_msg,
                "kd": kd,
            }
            if not ok_v:
                fail("attestation", f"{algo}: openssl verify failed: {v_msg}")
            if not kd.get("present"):
                fail("attestation", f"{algo}: {kd.get('error')}")
                continue
            rot = kd.get("rootOfTrust") or {}
            if rot.get("deviceLocked") is not True:
                fail("attestation", f"{algo}: RootOfTrust.deviceLocked={rot.get('deviceLocked')}")
            if rot.get("verifiedBootState") != 0:
                fail("attestation", f"{algo}: RootOfTrust.verifiedBootState={rot.get('verifiedBootState')}")
            vbh = str(rot.get("verifiedBootHash_hex", "")).lower()
            if not vbh or vbh != prop_vbmeta:
                fail("attestation_cross_layer", f"{algo}: RootOfTrust.verifiedBootHash({vbh[:16]}...) != ro.boot.vbmeta.digest({prop_vbmeta[:16]}...)")
            os_patch = str(kd.get("osPatchLevel", ""))
            expected_ym = prop_patch.replace("-", "")[:6]
            os_ver = int(kd.get("osVersion", 0) or 0)
            os_major = os_ver // 10000
            fw_sdk = int(fw_build.get("sdk", 33) or 33)
            is_pif_split = (
                prop_release.isdigit()
                and int(prop_release) != 13
                and fw_sdk == 33
                and os_major == 13
            )
            if is_pif_split:
                info["attestation_pif_split"] = True
            if expected_ym and os_patch != expected_ym and not is_pif_split:
                fail("attestation_cross_layer", f"{algo}: osPatchLevel({os_patch}) != Build.VERSION.SECURITY_PATCH({prop_patch})")
            if prop_release.isdigit() and os_major != int(prop_release) and not is_pif_split:
                fail("attestation_cross_layer", f"{algo}: osVersion({os_ver} -> A{os_major}) != Build.VERSION.RELEASE({prop_release})")
            att_ver = int(kd.get("attestationVersion", 0) or 0)
            km_ver = int(kd.get("keyMasterVersion", 0) or 0)
            if len(chain) >= 5 or att_ver >= 200:
                if att_ver < 300 or km_ver < 300:
                    fail("attestation_cross_layer", f"{algo}: RKP KeyMint chain requires 300/300, got {att_ver}/{km_ver}")
            att_model = str(kd.get("attestationModel", "")).strip()
            if att_model and prop_model and att_model != prop_model:
                fail("attestation_cross_layer", f"{algo}: tag 717 attestationModel({att_model!r}) != Build.MODEL({prop_model!r})")

    return {"passed": len(failures) == 0, "info": info, "failures": failures}


def main() -> int:
    ap = argparse.ArgumentParser(description="DarkLor live adversarial leak & 4-layer gate")
    ap.add_argument("--host", help="Direct darklord IP (USB-Direct or LAN); auto-discovers if omitted")
    ap.add_argument("--port", type=int, default=DEFAULT_TCP_PORT)
    ap.add_argument("--secret", help="Hex auth secret (defaults to host/appsettings.local.json)")
    ap.add_argument("--min-ram-gb", type=float, default=8.0)
    ap.add_argument("--min-storage-gb", type=float, default=95.0)
    ap.add_argument("--no-keybox", action="store_true", help="Skip keybox attestation requirement")
    ap.add_argument("--out", help="Save full raw audit JSON to this path")
    ap.add_argument("--install-apk", help="Install an APK via Zero-ADB INSTALL_APK before running audit")
    ap.add_argument("--from-json", help="Evaluate an already-captured audit JSON file offline")
    ap.add_argument(
        "--allow-zygote-os-version",
        action="store_true",
        help="Allow clean 4.9.118 (0 -dirty) in unchangeable Java os.version while enforcing uname & -dirty checks",
    )
    args = ap.parse_args()

    if args.from_json:
        audit = json.loads(Path(args.from_json).read_text(encoding="utf-8"))
    else:
        repo_root = Path(__file__).resolve().parents[2]
        secret = load_secret(args.secret, repo_root / "host" / "appsettings.local.json")
        if args.host:
            host, port = args.host, args.port
        else:
            host, port, disc = discover_host(secret)
            print(f"[DISCOVERED] serial={disc.get('serial')} host={host}:{port} usb_mode={disc.get('usb_mode')} adbd={disc.get('adbd_running')}")
        client = DarkLorTcpClient(host, port, secret)
        try:
            st = client.status()
            print(f"[STATUS] hw_serial={st.get('hw_serial')} usb_ip={st.get('usb_ip')} lan_ip={st.get('lan_ip')} adbd={st.get('adbd_running')} keybox={st.get('keybox_present')} pif={st.get('pif_present')}")
            if args.install_apk:
                out_inst = client.install_apk(Path(args.install_apk))
                print(f"[INSTALL_APK] {args.install_apk} -> {out_inst}")
            audit = client.self_audit()
        finally:
            client.close()

    if args.out:
        Path(args.out).parent.mkdir(parents=True, exist_ok=True)
        Path(args.out).write_text(json.dumps(audit, indent=2), encoding="utf-8")

    result = evaluate_audit(
        audit,
        min_ram_gb=args.min_ram_gb,
        expect_keybox=not args.no_keybox,
        min_storage_gb=args.min_storage_gb,
        allow_zygote_os_version=args.allow_zygote_os_version,
    )
    inf = result["info"]
    print(
        f"[SUMMARY] props={inf.get('all_props_count')} cores={inf.get('cpu_core_count')} "
        f"ram={inf.get('mem_total_gb')}GB storage={inf.get('storage_data_gb')}GB "
        f"codecs={inf.get('media_codec_count')} sensors={inf.get('sensor_count')} "
        f"pkgs={inf.get('visible_package_count')} first_api={inf.get('first_api_level')} "
        f"uname={inf.get('uname_release')!r}"
    )
    for algo, asumm in (inf.get("attestation_summary") or {}).items():
        kd = asumm.get("kd") or {}
        rot = kd.get("rootOfTrust") or {}
        print(
            f"[ATTEST:{algo.upper()}] len={asumm.get('chain_len')} openssl_ok={asumm.get('openssl_ok')} "
            f"ver={kd.get('attestationVersion')}/{kd.get('keyMasterVersion')} sec={kd.get('attestationSecurityLevel')} "
            f"osVer={kd.get('osVersion')} osPatch={kd.get('osPatchLevel')} model={kd.get('attestationModel')!r} "
            f"locked={rot.get('deviceLocked')} vbState={rot.get('verifiedBootState')} "
            f"vbh={str(rot.get('verifiedBootHash_hex', ''))[:16]}..."
        )

    failures: dict[str, list[str]] = result["failures"]
    if not failures:
        print("LIVE_ADVERSARIAL_GATE: PASS (0 leaks across all 25 surfaces, 4-layer consistent)")
        return 0

    total = sum(len(v) for v in failures.values())
    print(f"LIVE_ADVERSARIAL_GATE: FAIL ({total} findings across {len(failures)} surfaces)")
    for surf, items in failures.items():
        print(f"  [{surf}] ({len(items)}):")
        for item in items[:25]:
            print(f"    - {item}")
        if len(items) > 25:
            print(f"    ... +{len(items) - 25} more")
    return 1


if __name__ == "__main__":
    sys.exit(main())
