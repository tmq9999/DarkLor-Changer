from pathlib import Path
import json
import re
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
SCHEMA = json.loads(Path('shared/schema/audit-report-v1.schema.json').read_text())


def _flatten_required(node, prefix=''):
    req = node.get('required', [])
    out = [f'{prefix}{x}' for x in req]
    for name, prop in node.get('properties', {}).items():
        if isinstance(prop, dict) and prop.get('type') == 'object':
            out += _flatten_required(prop, f'{prefix}{name}.')
    return out


def _sources():
    return '\n'.join(p.read_text() for p in [
        ROOT/'src/com/darklor/audit/AuditCollector.java',
        ROOT/'jni/native_probe.cpp',
    ])


def test_manifest_is_unprivileged_and_receiver_contract():
    manifest = ET.parse(ROOT/'AndroidManifest.xml').getroot()
    assert manifest.get('{http://schemas.android.com/apk/res/android}sharedUserId') != 'android.uid.system'
    text = (ROOT/'AndroidManifest.xml').read_text()
    forbidden = ['sharedUserId="android.uid.system"','android.permission.','signature']
    for needle in forbidden:
        assert needle not in text
    assert 'com.darklor.audit.AuditReceiver' in text


def test_audit_collector_populates_every_schema_required_key():
    src = _sources()
    for key in _flatten_required(SCHEMA):
        leaf = key.split('.')[-1]
        assert leaf in src
    for needle in [
        'can_read_darklor_cache', 'can_connect_darklord_socket', 'su_found',
        'tun0_present', 'transport_vpn', 'adb_enabled_visible', 'mock_location_visible',
        'development_settings_visible', 'play_integrity', 'deviceUniqueId',
        'glGetString', 'vkGetPhysicalDeviceProperties', '/proc/cmdline', '/proc/cpuinfo',
        '/proc/version', '/proc/sys/kernel/random/boot_id', '/sys/class/net/wlan0/address',
    ]:
        assert needle in src
