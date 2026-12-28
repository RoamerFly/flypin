#!/usr/bin/env bash
# Run only in a dedicated, non-root, offline cgroup v2 test container.
set -euo pipefail
cg=/sys/fs/cgroup
[[ $EUID != 0 && ${FLYPIN_CONTAINER_TEST:-} == 1 && $# == 2 && -x $2 ]]
[[ $1 == x11 || $1 == wayland ]]
limit=$(<"$cg/memory.max")
[[ $limit =~ ^[0-9]+$ && $(<"$cg/memory.swap.max") == 0 ]]
[[ -z ${DISPLAY:-} && -z ${WAYLAND_DISPLAY:-} && -z ${DBUS_SESSION_BUS_ADDRESS:-} ]]
export HOME="$(mktemp -d /tmp/flypin-memory.XXXXXXXX)"
export XDG_RUNTIME_DIR="$HOME" XDG_CACHE_HOME="$HOME/cache" XDG_SESSION_TYPE="$1"
echo "CONTAINER desktop=$1 limit=$limit swap=0"
function report() {
    echo "PEAK bytes=$(<"$cg/memory.peak")"
    cat "$cg/memory.events" "$cg/memory.pressure"
    if [[ -n ${wpid:-} ]]; then
        kill "$wpid" 2>/dev/null || true
        wait "$wpid" || true
    fi
}
trap report EXIT
run=(python3 -Bu "$(dirname "$0")/verify_image_queue.py" "$2" --large --turns 300 --keep-alive --heap-mib 128 --trace)
if [[ $1 == x11 ]]; then
    xvfb-run -a -s "-screen 0 1280x800x24 -nolisten tcp" dbus-run-session -- "${run[@]}"
else
    export WAYLAND_DISPLAY=flypin-test
    weston --backend=headless-backend.so --width=1280 --height=800 --no-config --socket="$WAYLAND_DISPLAY" --idle-time=0 >"$HOME/weston.log" 2>&1 &
    wpid=$!
    for i in {1..60}; do test -S "$HOME/$WAYLAND_DISPLAY" && break; sleep .1; done
    test -S "$HOME/$WAYLAND_DISPLAY"
    dbus-run-session -- "${run[@]}"
fi
awk '$1 ~ /^oom/ && $2 != 0 {exit 1}' "$cg/memory.events"
echo "PASS no cgroup OOM"
