#!/usr/bin/env bash
set -euo pipefail
sudo apt-get update
sudo apt-get install -y repo git-lfs zstd bc bison build-essential ccache curl flex g++-multilib gcc-multilib gnupg gperf imagemagick lib32ncurses5-dev lib32z1-dev liblz4-tool libncurses5 libncurses5-dev libsdl1.2-dev libssl-dev libwxgtk3.0-gtk3-dev libxml2 libxml2-utils lzop pngcrush rsync schedtool squashfs-tools xsltproc zip zlib1g-dev openjdk-11-jdk python3
mkdir -p "${ANDROID_BUILD_TOP:-$HOME/android/lineage}/.repo/local_manifests"
cp "$(dirname "$0")/../manifests/darklor_star2lte.xml" "${ANDROID_BUILD_TOP:-$HOME/android/lineage}/.repo/local_manifests/"
cd "${ANDROID_BUILD_TOP:-$HOME/android/lineage}"
repo init -u https://github.com/LineageOS/android.git -b lineage-20.0 --git-lfs
repo sync -j"$(nproc)" --no-clone-bundle
