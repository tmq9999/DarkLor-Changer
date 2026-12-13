from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def test_zero_adb_init_and_scrcpy_contract():
    rc = (ROOT / "rom/vendor/darklor/init/init.darklor.rc").read_text(encoding="utf-8")
    assert "on property:sys.darklor.usb_mode=rndis" in rc
    assert "on property:sys.darklor.usb_mode=ncm" in rc
    assert "on property:sys.darklor.scrcpy=start" in rc
    assert "service darklor_scrcpy /system/bin/sh /system/bin/darklor_scrcpy.sh" in rc
    assert "seclabel u:r:shell:s0" in rc
    assert "setprop sys.darklor.hw_serial ${ro.boot.serialno}" in rc

    scrcpy_sh = (ROOT / "rom/vendor/darklor/init/darklor_scrcpy.sh").read_text(encoding="utf-8")
    assert "com.genymobile.scrcpy.Server" in scrcpy_sh
    assert "tunnel_forward=true" in scrcpy_sh
    assert "/cache/darklor/scrcpy-server.jar" in scrcpy_sh

    mk = (ROOT / "rom/vendor/darklor/darklor.mk").read_text(encoding="utf-8")
    assert "darklor_scrcpy.sh" in mk


def test_zero_adb_sepolicy_and_usb_patch_contract():
    te = (ROOT / "rom/vendor/darklor/sepolicy/private/darklord.te").read_text(encoding="utf-8")
    assert "net_bind_service" in te
    assert "usb_control_prop" in te
    assert "ctl_adbd_prop" in te
    assert "allow darklord shell:unix_stream_socket connectto;" in te
    assert "shell_data_file" not in te
    assert "allowxperm darklord self:udp_socket ioctl" in te
    assert "r_dir_file(darklord, sysfs_net)" in te
    assert "serialno_prop" not in te
    pr_te = (ROOT / "rom/vendor/darklor/sepolicy/private/privileged_readers.te").read_text(encoding="utf-8")
    assert "shell" in pr_te and "cache_file:dir search" in pr_te
    rpc_h = (ROOT / "rom/vendor/darklor/daemon/include/darklor/rpc_protocol.h").read_text(encoding="utf-8")
    assert "/cache/darklor/darklor_scrcpy.args" in rpc_h

    usb_patch = (
        ROOT / "rom/patches/device_samsung_exynos9810-common/0001-darklor-usb-pinned-serial-and-init.patch"
    ).read_text(encoding="utf-8")
    assert "+    stop adbd" in usb_patch
    assert "+on property:sys.usb.config=ncm" in usb_patch


def test_settings_hide_dev_options_toggle_contract():
    patch = (
        ROOT / "rom/patches/frameworks_base/0002-darklor-settings-adb-hide-and-ssaid.patch"
    ).read_text(encoding="utf-8")
    assert "ID_HIDE_DEV_OPTIONS" in patch
