#!/usr/bin/env bash
# Simulated xdg-desktop-portal on a private Wayland compositor.
set -euo pipefail
app=$(realpath "$1")
fixture=$(realpath "$(dirname "$0")/portal_fixture.py")
if [[ $# == 1 ]]; then
    exec /usr/bin/python3 -c '
import os, subprocess, sys, tempfile
with tempfile.TemporaryDirectory(prefix="flypin-questions-") as home:
    os.environ["XDG_RUNTIME_DIR"] = home
    sys.exit(subprocess.call(["bash",sys.argv[1],sys.argv[2],"isolated"]))
' "$0" "$app"
fi
[[ $# == 2 && $2 == isolated && -d ${XDG_RUNTIME_DIR:?} ]]
export HOME="$XDG_RUNTIME_DIR" WAYLAND_DISPLAY=flypin-chat XDG_SESSION_TYPE=wayland
unset DISPLAY DBUS_SESSION_BUS_ADDRESS
weston --backend=headless-backend.so --socket="$WAYLAND_DISPLAY" --idle-time=0 --width=1440 --height=1000 &
server=$!
cleanup() {
    kill "$server" 2>/dev/null || true
    wait "$server" || true
}
trap cleanup EXIT
for _ in {1..50}; do
    if [[ -S "$XDG_RUNTIME_DIR/$WAYLAND_DISPLAY" ]]; then break; fi
    sleep .1
done
test -S "$XDG_RUNTIME_DIR/$WAYLAND_DISPLAY"
export FLYPIN_TEST_QUESTION_PORTAL=1
dbus-run-session -- timeout 80 /usr/bin/python3 -Bu "$fixture" --window "$app"
