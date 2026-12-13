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
        "activity_service:service_manager find",
        "allow system_server darklord:fifo_file { getattr write };",
        "allow darklord { storage_file mnt_user_file }:lnk_file r_file_perms;",
        "proc_net:file { open read getattr }",
        "dontaudit darklord kmsg_device:chr_file write;",
    ):
        assert required in te, f"missing required operational darklord.te rule: {required}"
    assert "create_stream_socket_perms" not in te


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
