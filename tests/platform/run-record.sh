#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
if [[ ${1:-} == --audio && ${2:-} != session ]]; then
    test "${GITHUB_ACTIONS:-}" = true
    export XDG_RUNTIME_DIR=$(mktemp -d)
    unset DBUS_SESSION_BUS_ADDRESS DISPLAY WAYLAND_DISPLAY PULSE_SERVER
    exec dbus-run-session -- bash run-record.sh --audio session
fi
folder=$(mktemp -d)
pids=()
cleanup() {
    for pid in "${pids[@]}"; do kill "$pid" 2>/dev/null || true; done
    rm -f "$folder/sample.mp4"
    rmdir "$folder"
}
trap cleanup EXIT
options=()
if [[ ${1:-} == --audio ]]; then
    test "${GITHUB_ACTIONS:-}" = true
    pipewire & pids+=("$!")
    wireplumber & pids+=("$!")
    pipewire-pulse & pids+=("$!")
    export PULSE_SERVER="unix:$XDG_RUNTIME_DIR/pulse/native"
    for i in {1..50}; do
        if pactl info >/dev/null 2>&1; then break; fi
        sleep 0.1
    done
    export PULSE_SINK=flypin_test
    pactl load-module module-null-sink sink_name=flypin_test rate=48000
    sleep 1
    pactl list short sources
    options+=(--audio)
fi
xvfb-run -a -s "-screen 0 320x160x24 -noreset -nolisten tcp" env FLYPIN_XVFB_TEST=1 \
    timeout 30 python3 -B x11_record.py "$folder/sample.mp4" "${options[@]}"
