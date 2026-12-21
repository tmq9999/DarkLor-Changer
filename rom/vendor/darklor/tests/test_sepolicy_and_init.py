import os
import pathlib
import re
import shutil
import subprocess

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
    assert "darklor_pending_wipe" in rc
    assert rc.index("on post-fs-data") < rc.index("darklor_pending_wipe") < rc.index("exec_start darklor_failclosed")
    assert "service darklord /system/bin/darklord" in rc
    assert "socket darklord stream+listen 0660 root shell u:object_r:darklord_socket:s0" in rc


def _is_valid_darklord_socket_line(line: str) -> bool:
    return bool(
        re.fullmatch(
            r"\s*socket\s+darklord\s+stream\+listen\s+0660\s+root\s+shell\s+u:object_r:darklord_socket:s0\s*",
            line,
        )
    )


def test_init_socket_contract_matches_stream_listen():
    rc = (BASE / "init/init.darklor.rc").read_text(encoding="utf-8")
    socket_lines = [line for line in rc.splitlines() if "socket darklord" in line]
    assert len(socket_lines) == 1
    assert _is_valid_darklord_socket_line(socket_lines[0])
    assert "0666" not in rc

    # Reject insecure or unlabeled mutations of the socket directive.
    assert not _is_valid_darklord_socket_line("    socket darklord stream 0660 root shell")
    assert not _is_valid_darklord_socket_line("    socket darklord stream+listen 0666 root shell u:object_r:darklord_socket:s0")
    assert not _is_valid_darklord_socket_line("    socket darklord stream+listen 0660 root shell")


def test_darklord_te_grants_safe_wipe_pm_and_timezone_without_neverallow_violations():
    te = (BASE / "sepolicy/private/darklord.te").read_text(encoding="utf-8")
    for required in (
        "binder_use(darklord)",
        "binder_call(darklord, system_server)",
        "binder_call(system_server, darklord)",
        "package_service:service_manager find",
        "shell_exec:file",
        "toolbox_exec:file",
        "system_file:file",
        "media_rw_data_file",
        "set_prop(darklord, exported_system_prop)",
        "set_prop(darklord, system_prop)",
        "set_prop(darklord, powerctl_prop)",
    ):
        assert required in te, f"missing required darklord.te rule: {required}"

    # Android 13 system/sepolicy neverallow forbids these for non-init/system_server domains.
    assert "dropbox_data_file" not in te
    assert "keystore_data_file" not in te
    assert not re.search(r"system_data_file:file\b", te)


def test_darklord_te_grants_tproxy_audit_and_storage_symlink_rules():
    te = (BASE / "sepolicy/private/darklord.te").read_text(encoding="utf-8")
    for required in (
        "net_domain(darklord)",
        "net_raw",
        "net_admin",
        "netlink_route_socket",
        "nlmsg_write",
        "darklord_exec:file rx_file_perms",
        "domain_auto_trans(darklord, netutils_wrapper_exec, netutils_wrapper)",
        "allow netutils_wrapper darklord:fd use;",
        "activity_service:service_manager find",
        "allow system_server darklord:fifo_file { getattr read write };",
        "allow darklord { storage_file mnt_user_file }:lnk_file r_file_perms;",
        "proc_net:file { open read getattr }",
        "selinux_check_context(darklord)",
        "dontaudit darklord vendor_toolbox_exec:file getattr;",
        "dontaudit darklord kmsg_device:chr_file write;",
        "allow darklord { app_data_file privapp_data_file }:{ sock_file fifo_file }",
    ):
        assert required in te, f"missing required operational darklord.te rule: {required}"
    assert "create_stream_socket_perms" not in te
    gms_te = (BASE / "sepolicy/private/gmscore_app.te").read_text(encoding="utf-8")
    assert "dontaudit gmscore_app { system_adbd_prop adbd_prop }:file r_file_perms;" in gms_te


def test_init_te_allows_unlinking_pending_wipe_marker():
    init_te = (BASE / "sepolicy/private/init.te").read_text(encoding="utf-8")
    assert "darklor_data_file:file" in init_te and "unlink" in init_te
    assert "darklor_data_file:dir" in init_te and "create_dir_perms" in init_te


def test_privileged_readers_allows_keystore_cache_dir_search():
    pr_te = (BASE / "sepolicy/private/privileged_readers.te").read_text(encoding="utf-8")
    assert "allow keystore cache_file:dir search;" in pr_te
    assert "allow keystore darklor_data_file:file { r_file_perms unlink };" in pr_te
    assert "allow keystore darklor_data_file:dir { search read open getattr write remove_name };" in pr_te


def test_init_rc_sets_cache_and_keystore_marker_permissions_before_late_fs():
    rc = (BASE / "init/init.darklor.rc").read_text(encoding="utf-8")
    for snippet in (
        "on post-fs",
        "chmod 0771 /cache",
        "chmod 0711 /cache/darklor",
        "mkdir /cache/darklor/ks 0770 root keystore",
        "chown root keystore /cache/darklor/ks",
        "chmod 0770 /cache/darklor/ks",
    ):
        assert snippet in rc, f"missing init.darklor.rc permission directive: {snippet}"
    assert rc.index("on post-fs\n") < rc.index("on post-fs-data\n")


def _find_posix_sh():
    candidates = [
        "/bin/sh",
        r"C:\Program Files\Git\bin\sh.exe",
        r"C:\Program Files\Git\usr\bin\sh.exe",
        shutil.which("sh"),
        shutil.which("bash"),
    ]
    for candidate in candidates:
        if not candidate or not os.path.isfile(candidate):
            continue
        if "WindowsApps" in candidate or "System32\\bash" in candidate:
            continue
        return candidate
    return None


def _run_failclosed_script(tmp_path, conf_content):
    tmp_path.mkdir(parents=True, exist_ok=True)
    sh = _find_posix_sh()
    assert sh is not None, "POSIX sh is required to verify darklor_failclosed.sh behavior"
    script = BASE / "init/darklor_failclosed.sh"
    log_file = tmp_path / "ipt.log"
    fake_ipt4 = tmp_path / "fake_ipt4.sh"
    fake_ipt6 = tmp_path / "fake_ipt6.sh"
    fake_ipt4.write_text(
        f"#!/bin/sh\necho \"iptables $@\" >> '{log_file.as_posix()}'\nexit 0\n",
        encoding="utf-8",
        newline="\n",
    )
    fake_ipt6.write_text(
        f"#!/bin/sh\necho \"ip6tables $@\" >> '{log_file.as_posix()}'\nexit 0\n",
        encoding="utf-8",
        newline="\n",
    )
    os.chmod(fake_ipt4, 0o755)
    os.chmod(fake_ipt6, 0o755)

    conf_path = tmp_path / "proxy.conf"
    if conf_content is not None:
        conf_path.write_text(conf_content, encoding="utf-8", newline="\n")

    env = os.environ.copy()
    env["DARKLOR_PROXY_CONF"] = conf_path.as_posix()
    env["IPTABLES"] = fake_ipt4.as_posix()
    env["IP6TABLES"] = fake_ipt6.as_posix()
    res = subprocess.run([sh, script.as_posix()], env=env, capture_output=True, text=True, check=False)
    assert res.returncode == 0, f"darklor_failclosed.sh failed: rc={res.returncode} stderr={res.stderr}"
    if not log_file.exists():
        return []
    return [line for line in log_file.read_text(encoding="utf-8").splitlines() if line.strip()]


def test_failclosed_script_defaults_fail_open_and_only_arms_for_configured_proxy(tmp_path):
    script_text = (BASE / "init/darklor_failclosed.sh").read_text(encoding="utf-8")
    assert "fail_closed=0" in script_text
    assert "[ -f \"$CONF\" ] || exit 0" in script_text
    assert "\r\n" not in (BASE / "init/darklor_failclosed.sh").read_bytes().decode("latin1")

    # 1. Absent proxy.conf -> NEVER blocks apps (Play Store / GMS have normal internet).
    assert _run_failclosed_script(tmp_path / "absent", None) == []

    # 2. proxy.conf with fail_closed=1 but missing/blank host= -> NEVER blocks.
    assert _run_failclosed_script(tmp_path / "no_host", "fail_closed=1\n") == []
    assert _run_failclosed_script(tmp_path / "blank_host", "host=   \t \nfail_closed=1\n") == []

    # 3. proxy.conf with host= and fail_closed=0 (or omitted) -> NEVER blocks.
    assert _run_failclosed_script(tmp_path / "fc_zero", "host=198.51.100.7\nport=1080\nfail_closed=0\n") == []
    assert _run_failclosed_script(tmp_path / "fc_omitted", "host=198.51.100.7\nport=1080\n") == []

    # 4. proxy.conf with non-empty host= AND fail_closed=1|true|yes -> arms oem_darklor_fc for v4 & v6.
    for val in ("1", "true", "yes"):
        calls = _run_failclosed_script(
            tmp_path / f"fc_{val}",
            f"scheme=socks5\nhost= 198.51.100.7 \r\nport=1080\nfail_closed={val}\r\n",
        )
        assert any("iptables -w -A oem_darklor_fc -p tcp -j REJECT" in c for c in calls), calls
        assert any("ip6tables -w -A oem_darklor_fc -j DROP" in c for c in calls), calls


def test_boot_screen_disables_auto_rotate_by_default():
    boot_sh = (BASE / "init/darklor_boot_screen.sh").read_text(encoding="utf-8")
    assert "put system accelerometer_rotation 0" in boot_sh
    assert "put system user_rotation 0" in boot_sh
    assert "user-rotation lock 0" in boot_sh
    assert "\r\n" not in (BASE / "init/darklor_boot_screen.sh").read_bytes().decode("latin1")


def test_init_rc_runs_darklor_postboot_props_and_locks_oem_unlock():
    rc = (BASE / "init/init.darklor.rc").read_text(encoding="utf-8")
    assert "on property:sys.boot_completed=1" in rc
    assert "darklor_postboot_props" in rc
    assert "on property:sys.oem_unlock_allowed=1" in rc
    assert "setprop sys.oem_unlock_allowed 0" in rc
    assert "on property:sys.darklor.resync_props=1" in rc

