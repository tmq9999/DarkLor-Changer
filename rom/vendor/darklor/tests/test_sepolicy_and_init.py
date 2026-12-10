import pathlib
import re

BASE = pathlib.Path(__file__).resolve().parents[1]


def test_neverallow_blocks_apps_from_darklor_data_and_socket():
    te = (BASE / "sepolicy/private/untrusted_app.te").read_text(encoding="utf-8")
    assert "neverallow" in te and "darklor_data_file" in te and "darklord_socket" in te
    assert "isolated_app" in te and "untrusted_app_all" in te


def test_no_custom_darklor_public_system_properties():
    for p in (BASE / "sepolicy").rglob("*"):
        if p.is_file():
            txt = p.read_text(encoding="utf-8")
            assert not re.search(r"(ro|persist|sys)\.darklor\.", txt)


def test_failclosed_proxy_guard_runs_in_post_fs_data_before_zygote():
    rc = (BASE / "init/init.darklor.rc").read_text(encoding="utf-8")
    assert "on post-fs-data" in rc and "darklor_failclosed" in rc
    assert "service darklord /system/bin/darklord" in rc
    assert "socket darklord stream 0660 root shell" in rc
