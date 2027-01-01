#!/usr/bin/env bash
# Linux x86-64, ordinary user, bash, gcc, zlib headers, GNU patch, dpkg-deb.
# Usage: bash scripts/mac_cross/build_dmg_tools.sh ~/flypin-dmg-tools [--fetch]
# Without --fetch, supply hfsprogs.deb and libdmg.tar.gz in the target directory.
# No binary tools go into the application. The patch is for the GPLv3 upstream
# https://github.com/planetbeing/libdmg-hfsplus/tree/7ac55ec64c96f7800d9818ce64c79670e7f02b67
# It adds UTF-8 names to the hfsplus add/ls paths and labels Apple_HFS correctly.
# mkfs.hfsplus and fsck.hfsplus come from Ubuntu 24.04 noble/universe hfsprogs
# https://packages.ubuntu.com/noble/hfsprogs (SHA-256 from the Ubuntu APT index).
set -euo pipefail
umask 077
if [[ $EUID == 0 || $(uname -sm) != "Linux x86_64" ]]; then
    echo 'Run as a regular Linux x86-64 user' >&2
    exit 2
fi
if [[ $# -lt 1 || $# -gt 2 || ($# == 2 && $2 != --fetch) ]]; then
    echo 'Usage: bash build_dmg_tools.sh DIRECTORY [--fetch]' >&2
    exit 2
fi
here=$(cd -- "$(dirname -- "$0")" && pwd -P)
mkdir -p -- "$1"
cd -- "$1"
base=$(pwd -P)
if [[ -e bin || -L bin ]]; then
    echo 'Use a new tool directory. Existing bin will not be replaced.' >&2
    exit 2
fi
work=$(mktemp -d "$base/build.XXXXXXXX")
archive() {
    local file=$1 digest=$2 url=$3
    if [[ ! -e $file && ! -L $file && $fetch == yes ]]; then
        curl --proto '=https' --proto-redir '=https' -fsSL --max-time 150 -o "$work/$file" "$url"
        printf '%s  %s\n' "$digest" "$work/$file" | sha256sum -c -
        mv -n -- "$work/$file" "$file"
    fi
    [[ -f $file && ! -L $file ]]
    printf '%s  %s\n' "$digest" "$file" | sha256sum -c -
}
fetch=no
if [[ $# == 2 ]]; then fetch=yes; fi
archive hfsprogs.deb 21aab68916cdba913b8571f1d83285f958878d2378255ee87a225575b917b77f \
    https://archive.ubuntu.com/ubuntu/pool/universe/h/hfsprogs/hfsprogs_540.1.linux3-5build3_amd64.deb
archive libdmg.tar.gz 56fbdc48ec110966342f0ecddd6f8f89202f4143ed2a3336e42bbf88f940850c \
    https://codeload.github.com/planetbeing/libdmg-hfsplus/tar.gz/7ac55ec64c96f7800d9818ce64c79670e7f02b67
dpkg-deb -x hfsprogs.deb "$work/hfsprogs"
mkdir "$work/src" "$work/bin"
tar -xzf libdmg.tar.gz -C "$work/src" --strip-components=1
cd "$work/src"
cp -p ../hfsprogs/sbin/{mkfs.hfsplus,fsck.hfsplus} ../bin/
# Normalize whitespace on the original tool files for the zero-context diff.
sed -i 's/[[:space:]]*$//' hfs/catalog.c hfs/utility.c dmg/dmglib.c
sed 's/\r$//' "$here/libdmg-hfsplus.patch" | patch -p1 --fuzz=0 --batch
flags=(-std=gnu11 -O2 -fno-strict-aliasing -D_FILE_OFFSET_BITS=64 -Iincludes -include common.h)
common=(common/abstractfile.c hfs/{btree,catalog,extents,fastunicodecompare,flatfile,hfscompress,hfslib,rawfile,utility,volume,xattr}.c)
gcc "${flags[@]}" "${common[@]}" hfs/hfs.c -o ../bin/hfsplus -lz -lm
gcc "${flags[@]}" "${common[@]}" dmg/{adc,base64,checksum,dmg,dmgfile,dmglib,filevault,io,partition,resources,udif}.c \
    -o ../bin/dmg -lz -lm
mv -T ../bin "$base/bin"
printf 'Local tools in %s/bin\n' "$base"
