#!/usr/bin/env python3
"""
DarkLor Phase 0 / Phase 3 Adversarial Leak Scanner & 4-Layer Consistency Gate.

Connects directly to darklord over USB-Direct / LAN TCP (:41935) using mutual-HMAC
auth (or explicit --host), invokes RUN_SELF_AUDIT on the real device (com.darklor.audit,
UID >= 10000), inspects all 10 surfaces against the stock S9+/Lineage blacklist,
parses the live AndroidKeyStore EC + RSA attestation chains (KeyDescription OID
1.3.6.1.4.1.11129.2.1.17), verifies chains with openssl, and enforces 4-layer
cross-consistency.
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

BLACKLIST_RE = re.compile(
    r"(samsung|exynos|9810|star2|g965|g960|shannon360|slsi_platform|odin_download|"
    r"snapqb|semco|warranty_bit|rfcal_date|ro\.boot\.em\.model|ro\.boot\.em\.did|ap_serial|dram_info|"
    r"lineage|seedvault|protonaosp|calyxos|mali|"
    r"darklor|test-keys|unofficial|mdfpp|universal9810|max86915|0x53)",
    re.IGNORECASE,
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


def discover_host(secret_hex: str, timeout: float = 2.5) -> tuple[str, int, dict[str, Any]]:
    nonce = secrets.token_hex(16)
    probe = f"DARKLOR_PROBE|{nonce}|{hmac_hex(secret_hex, 'probe:' + nonce)}".encode("ascii")

    targets: list[str] = ["255.255.255.255"]
    # Also probe any local 10.99.x.(4k+2) -> 10.99.x.(4k+1) USB-Direct peer directly.
    try:
        for info in socket.getaddrinfo(socket.gethostname(), None, socket.AF_INET):
            ip = info[4][0]
            parts = [int(x) for x in ip.split(".")]
            if len(parts) == 4 and parts[0] == 10 and parts[1] == 99 and (parts[3] % 4) == 2:
                targets.insert(0, f"10.99.{parts[2]}.{parts[3] - 1}")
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
            prio = 0 if host.startswith("10.99.") else 1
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


def evaluate_audit(
    audit: dict[str, Any],
    min_ram_gb: float = 8.0,
    expect_keybox: bool = True,
) -> dict[str, Any]:
    failures: dict[str, list[str]] = {}
    info: dict[str, Any] = {}

    def fail(surface: str, msg: str) -> None:
        failures.setdefault(surface, []).append(msg)

    # 1. all_props blacklist scan
    all_props = audit.get("all_props") or {}
    info["all_props_count"] = len(all_props)
    if not all_props:
        fail("all_props", "all_props missing or empty (DarkLorAudit needs Phase 0.1 upgrade)")
    for k, v in all_props.items():
        if BLACKLIST_RE.search(k) or BLACKLIST_RE.search(str(v)):
            fail("all_props", f"{k}={v}")

    # 2. verified_boot_props explicit check
    vb = audit.get("verified_boot_props") or {}
    for k, v in vb.items():
        if BLACKLIST_RE.search(k) or BLACKLIST_RE.search(str(v)):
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

    # 3. Kernel: uname, proc_version, cmdline, cpuinfo (all cores), soc0, meminfo
    kernel = audit.get("kernel") or {}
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
        if BLACKLIST_RE.search(txt):
            fail("kernel_uname", f"{label} hit blacklist: {txt[:120]}")

    cpuinfo = kernel.get("cpuinfo") or {}
    if BLACKLIST_RE.search(str(cpuinfo.get("hardware", ""))):
        fail("kernel_cpuinfo", f"Hardware={cpuinfo.get('hardware')}")
    cores = cpuinfo.get("cores") or []
    info["cpu_core_count"] = len(cores)
    if len(cores) < 8:
        fail("kernel_cpuinfo", f"Expected 8 cores in /proc/cpuinfo, got {len(cores)}")
    for c in cores:
        blob = " ".join(str(c.get(f, "")) for f in ("model_name", "implementer", "part", "features"))
        if BLACKLIST_RE.search(blob):
            fail("kernel_cpuinfo", f"core {c.get('processor')}: impl={c.get('implementer')} part={c.get('part')} model={c.get('model_name')}")
        if str(c.get("part", "")).lower() == "0x002":
            fail("kernel_cpuinfo", f"core {c.get('processor')} leaked Samsung Mongoose M3 part=0x002")

    soc0 = kernel.get("soc0") or {}
    for sk, sv in soc0.items():
        if BLACKLIST_RE.search(str(sv)):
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

    # 4. MediaCodecList
    codecs = audit.get("media_codecs") or []
    info["media_codec_count"] = len(codecs)
    if not codecs:
        fail("media_codecs", "media_codecs missing or empty")
    for mc in codecs:
        nm = str(mc.get("name", ""))
        cn = str(mc.get("canonical_name", ""))
        if BLACKLIST_RE.search(nm) or BLACKLIST_RE.search(cn):
            fail("media_codecs", f"name={nm} canonical={cn}")

    # 5. Sensors
    fw = audit.get("framework") or {}
    sensors = fw.get("sensors") or []
    info["sensor_count"] = len(sensors)
    for s in sensors:
        nm = str(s.get("name", ""))
        vd = str(s.get("vendor", ""))
        st = str(s.get("string_type", ""))
        if BLACKLIST_RE.search(nm) or BLACKLIST_RE.search(vd) or BLACKLIST_RE.search(st):
            fail("sensors", f"name={nm!r} vendor={vd!r} type={s.get('type')}")

    # 6. Packages & System Features
    pkgs = fw.get("visible_packages") or []
    info["visible_package_count"] = len(pkgs)
    for p in pkgs:
        if p == "com.darklor.audit":
            info["self_package_visible"] = True
            continue
        if BLACKLIST_RE.search(str(p)):
            fail("packages", str(p))
    for feat in (fw.get("system_features") or []):
        if BLACKLIST_RE.search(str(feat)):
            fail("system_features", str(feat))

    # 7. Native GFX / DRM
    gfx = audit.get("native_gfx_drm") or {}
    for gk in ("gl_vendor", "gl_renderer", "gl_version", "vk_vendor_id", "vk_device_name"):
        gv = str(gfx.get(gk, ""))
        if BLACKLIST_RE.search(gv):
            fail("native_gfx_drm", f"{gk}={gv}")

    # 8. Stealth & Settings
    stealth = audit.get("stealth_integrity") or {}
    if stealth.get("adb_enabled_visible") not in ("0", "", None):
        fail("stealth", f"adb_enabled_visible={stealth.get('adb_enabled_visible')}")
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

    # 9. On-Device KeyAttestation + 4-Layer Cross-Consistency
    attest = audit.get("attestation") or {}
    prop_vbmeta = str(vb.get("ro.boot.vbmeta.digest", "")).strip().lower()
    prop_patch = str((audit.get("properties") or {}).get("secure", {}).get("patch", "")).strip()
    prop_release = str((audit.get("properties") or {}).get("build", {}).get("release", "")).strip()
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
            if expected_ym and os_patch != expected_ym:
                fail("attestation_cross_layer", f"{algo}: osPatchLevel({os_patch}) != Build.VERSION.SECURITY_PATCH({prop_patch})")
            os_ver = int(kd.get("osVersion", 0) or 0)
            os_major = os_ver // 10000
            if prop_release.isdigit() and os_major != int(prop_release):
                fail("attestation_cross_layer", f"{algo}: osVersion({os_ver} -> A{os_major}) != Build.VERSION.RELEASE({prop_release})")

    return {"passed": len(failures) == 0, "info": info, "failures": failures}


def main() -> int:
    ap = argparse.ArgumentParser(description="DarkLor live adversarial leak & 4-layer gate")
    ap.add_argument("--host", help="Direct darklord IP (USB-Direct or LAN); auto-discovers if omitted")
    ap.add_argument("--port", type=int, default=DEFAULT_TCP_PORT)
    ap.add_argument("--secret", help="Hex auth secret (defaults to host/appsettings.local.json)")
    ap.add_argument("--min-ram-gb", type=float, default=8.0)
    ap.add_argument("--no-keybox", action="store_true", help="Skip keybox attestation requirement")
    ap.add_argument("--out", help="Save full raw audit JSON to this path")
    ap.add_argument("--install-apk", help="Install an APK via Zero-ADB INSTALL_APK before running audit")
    ap.add_argument("--from-json", help="Evaluate an already-captured audit JSON file offline")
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

    result = evaluate_audit(audit, min_ram_gb=args.min_ram_gb, expect_keybox=not args.no_keybox)
    inf = result["info"]
    print(
        f"[SUMMARY] props={inf.get('all_props_count')} cores={inf.get('cpu_core_count')} "
        f"ram={inf.get('mem_total_gb')}GB codecs={inf.get('media_codec_count')} "
        f"sensors={inf.get('sensor_count')} pkgs={inf.get('visible_package_count')} "
        f"first_api={inf.get('first_api_level')} uname={inf.get('uname_release')!r}"
    )
    for algo, asumm in (inf.get("attestation_summary") or {}).items():
        kd = asumm.get("kd") or {}
        rot = kd.get("rootOfTrust") or {}
        print(
            f"[ATTEST:{algo.upper()}] len={asumm.get('chain_len')} openssl_ok={asumm.get('openssl_ok')} "
            f"ver={kd.get('attestationVersion')}/{kd.get('keyMasterVersion')} sec={kd.get('attestationSecurityLevel')} "
            f"osVer={kd.get('osVersion')} osPatch={kd.get('osPatchLevel')} "
            f"locked={rot.get('deviceLocked')} vbState={rot.get('verifiedBootState')} "
            f"vbh={str(rot.get('verifiedBootHash_hex', ''))[:16]}..."
        )

    failures: dict[str, list[str]] = result["failures"]
    if not failures:
        print("LIVE_ADVERSARIAL_GATE: PASS (0 leaks, 4-layer consistent)")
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
