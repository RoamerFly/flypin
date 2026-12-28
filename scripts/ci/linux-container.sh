#!/usr/bin/env bash
# Invoked only as /suite/accept.sh inside a networkless Docker container.
set -euo pipefail
export LC_ALL=C.UTF-8
[[ $EUID = 0 && -f /.dockerenv && $0 = /suite/accept.sh && ! -e /sys/class/net/eth0 ]]
kind=$1
shift
[[ $kind = deb || $kind = rpm ]]
pkg="/fixture/package.$kind"
root=/opt/flypin
exe=/usr/bin/flypin
tests=/suite/prototypes/Save
fixtures=/suite/tests/fixtures
desktop=/usr/share/applications/flypin.desktop
mime=/usr/share/mime/packages/flypin.xml
install_pkg() {
    if [[ $kind = deb ]]; then
        dpkg -i "$pkg"
        [[ $(dpkg-query -W -f='${Version}' flypin) = "$(dpkg-deb -f "$pkg" Version)" ]]
    else
        rpm -U --replacepkgs "$pkg"
        [[ $(rpm -q --qf '%{VERSION}-%{RELEASE}' flypin) = "$(rpm -qp --qf '%{VERSION}-%{RELEASE}' "$pkg")" ]]
    fi
    [[ $(readlink -f "$exe") = "$root/FlyPin.Save" && ! -e "$root/env/data" ]]
    grep -Fx 'Exec=/usr/bin/flypin %F' "$desktop"
    grep -F 'pattern="*.flypin"' "$mime"
    for bin in FlyPin.Save env/bin/node env/bin/ffmpeg env/bin/wl-copy env/bin/flypin-capture-guard env/recorder/FlyPin.Recording; do
        runuser -u tester -- test -x "$root/$bin"
    done
}
as_user() {
    runuser -u tester -- env HOME="$home" XDG_DATA_HOME="$data" XDG_CACHE_HOME="$home/cache" \
        XDG_CONFIG_HOME="$home/config" XDG_RUNTIME_DIR="$home/runtime" \
        FLYPIN_TEST_PROFILE="$profile" FLYPIN_TEST_PROFILE_WRITE="$write" \
        FLYPIN_PRIVATE_XVFB=1 FLYPIN_PRIVATE_DESKTOP=1 FLYPIN_CONTAINER_TEST=1 \
        PYTHONDONTWRITEBYTECODE=1 "$@"
}
seat() {
    as_user xvfb-run -a -s "-screen 0 1440x900x24 -nolisten tcp" dbus-run-session -- "$@"
}
snapshot() {
    (cd "$root"; find . -type f -print0 | sort -z | xargs -0 sha256sum)
}
lifecycle() {
    # The package manager and the damaged files are in this ephemeral overlay only.
    write=1
    seat "$exe" --profile-smoke "$fixtures/ocr/table.png" "$home/保存 路径"
    [[ $(cat "$profile/pause-fullscreen") = 1 && -s "$home/保存 路径/sample.jpg" ]]
    as_user cp "$fixtures/history-019.flypin" "$profile/历史 2048.flypin"
    as_user cp "$fixtures/ocr/table.png" "$home/外部 图片.png"
    sha256sum "$profile/image-save.xml" "$profile/pause-fullscreen" "$profile/历史 2048.flypin" \
        "$home/外部 图片.png" "$home/保存 路径/sample.jpg" > /tmp/initial
    snapshot > /tmp/before
    for file in node ffmpeg wl-copy; do
        mv "$root/env/bin/$file" "/tmp/removed-$file"
    done
    write=0
    if seat "$exe" --table-smoke "$fixtures/ocr" "$home/missing"; then
        echo "Expected missing OCR component to be reported" >&2
        exit 1
    fi
    grep -F 'bin/node' "$home/missing/failure.txt"
    install_pkg
    snapshot > /tmp/repaired
    cmp /tmp/before /tmp/repaired
    sha256sum -c /tmp/initial
    seat "$exe" --profile-smoke "$fixtures/ocr/table.png" "$home/重装读取"
    [[ $(sed -n '2p' "$home/重装读取/profile.txt") = "$home/保存 路径" ]]
    [[ $(sed -n '3p' "$home/重装读取/profile.txt") = .jpg ]]
    echo "PASS offline reinstall restored $(wc -l < /tmp/repaired) files and remembered the previous user directory"
    if [[ $kind = deb ]]; then dpkg --purge flypin; else rpm -e flypin; fi
    for file in "$root" "$exe" "$desktop" "$mime" /usr/share/pixmaps/flypin.png; do
        [[ ! -e "$file" && ! -L "$file" ]]
    done
    sha256sum -c /tmp/initial
    echo "PASS uninstall retained settings, archive, external file and exported image"
}

if [[ $1 = --case ]]; then
    test_id=$2
    home=$(mktemp -d /tmp/flypin-ci.XXXXXX)
    chown tester "$home"
    data="$home/中文 资料"
    profile="$data/FlyPin/data"
    write=0
    install -d -m700 -o tester "$home/runtime"
    cd "$home"
    trap 'echo "case $test_id failed on line $LINENO"; find "$home" -name failure.txt -type f -exec head -c 900 {} \;' ERR
    case "$test_id" in
        deb-ocr)
            seat "$exe" --table-smoke "$fixtures/ocr" "$home/tables"
            python3 -Bu "$tests/verify_ocr_table.py" "$home/tables" ;;
        deb-codes)
            seat "$exe" --code-smoke "$fixtures/codes" "$home/codes"
            cat "$home/codes/codes.txt"
            [[ $(grep -c '^PASS' "$home/codes/codes.txt") = 9 ]] ;;
        deb-paste) seat python3 -Bu "$tests/verify_ocr_clipboard.py" "$exe" ;;
        deb-pins) seat python3 -Bu "$tests/verify_pin_exchange.py" "$exe" "$home/pins" ;;
        deb-review) seat python3 -Bu "$tests/verify_reviews.py" "$exe" "$home/review" ;;
        deb-conflict) seat python3 -Bu "$tests/verify_conflict.py" "$exe" --x11 ;;
        deb-portal)
            # Isolate all user data, but invoke the installed launcher and its own env.
            for tool in sway swaymsg swaybg grim slurp gdbus dbus-monitor pipewire pgrep; do
                command -v "$tool"
            done
            as_user env FLYPIN_SWAY_MODE=native FLYPIN_WLR_INSTALLED="$exe" \
                python3 -Bu "$tests/verify_wlr_question.py" "$root" ;;
        rpm-record) seat python3 -Bu /suite/prototypes/Recording/verify_linux_bundle.py "$root" ;;
        rpm-formats) seat python3 -Bu "$tests/verify_formats.py" "$exe" ;;
        deb-life|rpm-life) lifecycle ;;
        *) exit 2 ;;
    esac
    exit 0
fi

head -1 /etc/os-release
[[ ! -e $root && ! -e $exe && -f $pkg && $# -gt 0 ]]
install_pkg
failed=0
for test_id in "$@"; do
    echo "FLYPIN_START $test_id"
    started=$SECONDS
    rc=0
    timeout -k 5s 180s bash /suite/accept.sh "$kind" --case "$test_id" || rc=$?
    echo "FLYPIN_CASE $test_id $rc $((SECONDS - started))"
    if [[ $rc != 0 ]]; then failed=1; fi
done
exit "$failed"
