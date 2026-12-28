#!/usr/bin/env bash
# Test a local FlyPin AppImage in a disposable, unprivileged Sway desktop.
set -euo pipefail
app=$(realpath "${1:?expected AppImage path}")
test -f "$app"
tests=$(realpath "$(dirname "$0")")
case "${2:-window}" in
    window) client=1 redraw=1 resize=0 ;;
    resize) client=1 redraw=1 resize=1 ;;
    static) client=1 redraw=0 resize=0 ;;
    wallpaper) client=0 redraw=0 resize=0 ;;
    *) echo "expected window, resize, static or wallpaper" >&2; exit 2 ;;
esac
exec docker run --pull=never --rm --init --network none --shm-size 512m \
    -v "$app:/input.AppImage:ro" -v "$tests:/test:ro" \
    -e FLYPIN_WLR_NATIVE_ONLY="${FLYPIN_WLR_NATIVE_ONLY:-0}" -e FLYPIN_SWAY_MODE=native -e FLYPIN_SWAY_RECORD=portal -e FLYPIN_WLR_PORTAL=1 \
    -e FLYPIN_SWAY_CLIENT="$client" -e FLYPIN_SWAY_REDRAW="$redraw" -e FLYPIN_SWAY_RESIZE="$resize" \
    "${FLYPIN_SWAY_IMAGE:-flypin-sway-gtk:local}" bash -ec '
        test "$(id -u)" != 0
        cd /tmp
        cp /input.AppImage ./app
        chmod +x app
        ./app --appimage-extract >/dev/null
        sway --version
        dpkg-query -W xdg-desktop-portal xdg-desktop-portal-wlr gstreamer1.0-pipewire
        exec python3 -Bu /test/verify_wlr_question.py /tmp/squashfs-root/usr/bin
    '
