#!/usr/bin/env bash
# The compositor alone runs on Xvfb. FlyPin and GTK must use the new Wayland socket.
set -euo pipefail
if [[ $(id -u) == 0 ]]; then echo "Run as an unprivileged user" >&2; exit 2; fi
if [[ ${1:-} != --private-seat ]]; then
    [[ -x ${1:?expected linux-x64 desktop directory}/FlyPin.Save ]]
    xvfb-run -a -s "-screen 0 1280x760x24 -nolisten tcp" dbus-run-session -- bash "$0" --private-seat "$1"
    exit 0
fi
[[ ${XAUTHORITY:-} == *xvfb-run.* && ${DISPLAY:-} =~ ^:[0-9]+$ ]]
seat=$(mktemp -d)
cleanup() {
    if [[ -n ${weston_pid:-} ]]; then
        kill "$weston_pid" 2>/dev/null || true
        wait "$weston_pid" 2>/dev/null || true
    fi
    python3 -c 'import shutil,sys; shutil.rmtree(sys.argv[1])' "$seat"
}
trap cleanup EXIT
export HOME="$seat" XDG_RUNTIME_DIR="$seat" XDG_CONFIG_HOME="$seat/config" XDG_CACHE_HOME="$seat/cache" XDG_DATA_HOME="$seat/data"
unset WAYLAND_DISPLAY WAYLAND_SOCKET
weston --version
weston --backend=x11-backend.so --renderer=pixman --width=1200 --height=700 --socket=wayland-flypin --idle-time=0 --no-config > "$seat/weston.log" 2>&1 &
weston_pid=$!
for _ in {1..100}; do [[ -S "$seat/wayland-flypin" ]] && break; sleep .1; done
[[ -S "$seat/wayland-flypin" ]] || { cat "$seat/weston.log"; exit 1; }
sleep .6
xdotool mousemove 550 320 click 1
export FLYPIN_POINTER_HOST="$DISPLAY" WAYLAND_DISPLAY=wayland-flypin XDG_SESSION_TYPE=wayland GDK_BACKEND=wayland GITHUB_ACTIONS=true
unset DISPLAY
/usr/bin/python3 -Bu "$(dirname "$0")/verify_commands_wayland.py" "$2"
