# DarkLor LineageOS 20.0 star2lte VPS build

1. Copy `rom/config/darklor.env.example` to `rom/config/darklor.env` and fill `DARKLOR_AUTH_SECRET`, `DARKLOR_HOST_ADB_PUBKEY`, `SIGNING_KEYS_DIR`.
2. Run `rom/scripts/vps_bootstrap.sh`, then `repo sync` inside `~/android/lineage`.
3. Run `rom/scripts/apply_patches.sh`.
4. Run `rom/scripts/build_vps.sh` or an incremental target such as `--target bootimage|framework|darklord|keystore2`.
5. Flash only a verified Korean SM-G965N with `rom/scripts/flash_sm_g965n.sh`; the script checks `ro.boot.bootloader` and `gsm.version.baseband` for `G965N`.
