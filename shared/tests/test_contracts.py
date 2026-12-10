import json
import pathlib

ROOT = pathlib.Path(__file__).resolve().parents[2]


def test_profile_schema_covers_all_9_sections_and_4_sdk_modes():
    schema = json.loads((ROOT / "shared/schema/profile-v1.schema.json").read_text(encoding="utf-8"))
    required = set(schema["required"])
    assert required == {"meta", "build", "hardware", "telephony", "network", "location", "identifiers", "battery"}
    modes = set(schema["properties"]["build"]["properties"]["sdk_spoof_mode"]["enum"])
    assert modes == {"strict_match", "downward_full", "upward_safe", "pin_a13"}


def test_audit_schema_covers_all_5_layers():
    schema = json.loads((ROOT / "shared/schema/audit-report-v1.schema.json").read_text(encoding="utf-8"))
    assert set(schema["required"]) >= {"kernel", "properties", "native_gfx_drm", "framework", "stealth_integrity"}


def test_enriched_catalogs_exist_and_classify_sdk_modes():
    devices = json.loads((ROOT / "shared/catalogs/device-profiles.json").read_text(encoding="utf-8"))
    carriers = json.loads((ROOT / "shared/catalogs/carriers.json").read_text(encoding="utf-8"))
    assert len(devices) >= 3000
    assert len(carriers) >= 500
    for d in devices[:200]:
        assert d["gl_vendor"] and d["gl_renderer"] and d["vk_device_name"] and d["cpu_hardware"]
        assert d["default_sdk_spoof_mode"] in {"strict_match", "downward_full", "upward_safe"}
