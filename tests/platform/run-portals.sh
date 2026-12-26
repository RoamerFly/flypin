#!/bin/bash
# Disposable Linux CI sessions only, with no host graphical session attached.
set -euo pipefail
test "${GITHUB_ACTIONS:-}" = true
cd "$(dirname "$0")"
if [[ ${2:-} != session ]]; then
    export XDG_RUNTIME_DIR=$(mktemp -d)
    export XDG_SESSION_TYPE=wayland XDG_CURRENT_DESKTOP="$1" WAYLAND_DISPLAY=wayland-flypin
    export GDK_BACKEND=wayland QT_QPA_PLATFORM=wayland LIBGL_ALWAYS_SOFTWARE=1
    unset DISPLAY DBUS_SESSION_BUS_ADDRESS
    exec dbus-run-session -- bash run-portals.sh "$1" session
fi
dbus-update-activation-environment XDG_RUNTIME_DIR WAYLAND_DISPLAY XDG_CURRENT_DESKTOP XDG_SESSION_TYPE GDK_BACKEND QT_QPA_PLATFORM
pids=()
start() {
    "$@" >"$XDG_RUNTIME_DIR/$(basename "$1").log" 2>&1 &
    pids+=("$!")
}
cleanup() {
    for pid in "${pids[@]}"; do kill "$pid" 2>/dev/null || true; done
    for log in "$XDG_RUNTIME_DIR"/*.log; do echo "$(basename "$log")"; tail -12 "$log"; done
}
trap cleanup EXIT
start pipewire
start wireplumber
if [[ $1 == GNOME ]]; then
    gnome-shell --version
    start gnome-shell --headless --wayland --virtual-monitor 1280x720 --wayland-display "$WAYLAND_DISPLAY"
else
    kwin_wayland --version
    start kwin_wayland --virtual --width 1280 --height 720 --socket "$WAYLAND_DISPLAY"
fi
for attempt in {1..100}; do
    if test -S "$XDG_RUNTIME_DIR/$WAYLAND_DISPLAY"; then break; fi
    sleep 0.1
done
test -S "$XDG_RUNTIME_DIR/$WAYLAND_DISPLAY"
if [[ ${FLYPIN_SAVE_PROBE:-} == 1 ]]; then
    test -z "${DISPLAY:-}"
    cd ../../prototypes/Save
    gdbus wait --session --activate=org.freedesktop.portal.Desktop --timeout 25 org.freedesktop.portal.Desktop
    python verify.py bin/Release/net10.0/FlyPin.Save.dll --portal-recovery
    python verify_scroll.py bin/Release/net10.0/FlyPin.Save.dll
    dbus-run-session -- timeout 40 /usr/bin/python3 portal_fixture.py --window dotnet bin/Release/net10.0/FlyPin.Save.dll
    exit
fi
/usr/bin/python3 wayland_probe.py
gdbus wait --session --activate=org.freedesktop.portal.Desktop --timeout 25 org.freedesktop.portal.Desktop
/usr/bin/python3 -u portal_probe.py
