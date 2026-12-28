#!/usr/bin/env bash
# A fresh bus, PipeWire runtime, virtual sink and X server. Never use the
# default output device. Run with the path to the Linux recording fixture.
set -euo pipefail
if [[ $# == 1 ]]; then
    # The parent owns the temporary profile even if a fixture fails.
    exec python3 -c '
import os, subprocess, sys, tempfile
with tempfile.TemporaryDirectory(prefix="flypin-audio-") as root:
    os.environ["FLYPIN_AUDIO_SESSION"] = root
    sys.exit(subprocess.call(["bash", sys.argv[1], sys.argv[2], "prepare"]))
' "$0" "$1"
fi
if [[ $# == 2 && $2 == prepare ]]; then
    root=${FLYPIN_AUDIO_SESSION:?}
    export HOME="$root" XDG_RUNTIME_DIR="$root/run" XDG_CONFIG_HOME="$root/config"
    mkdir -m 700 "$XDG_RUNTIME_DIR" "$XDG_CONFIG_HOME"
    unset DBUS_SESSION_BUS_ADDRESS DISPLAY WAYLAND_DISPLAY PULSE_SERVER PIPEWIRE_REMOTE
    exec dbus-run-session -- bash "$0" "$1" session
fi
[[ $# == 2 && $2 == session && $XDG_RUNTIME_DIR == "$FLYPIN_AUDIO_SESSION/run" ]]
pids=()
cleanup() {
    for pid in "${pids[@]}"; do kill "$pid" 2>/dev/null || true; done
    wait || true
}
trap cleanup EXIT
export PULSE_SERVER="unix:$XDG_RUNTIME_DIR/pulse/native" PULSE_SINK=flypin_test
pipewire & pids+=("$!")
wireplumber & pids+=("$!")
pipewire-pulse & pids+=("$!")
for i in {1..60}; do
    if pactl info >/dev/null 2>&1; then break; fi
    sleep .1
done
pactl load-module module-null-sink sink_name=flypin_test rate=48000
pactl load-module module-null-sink sink_name=flypin_second rate=48000
sleep 1
env -u PULSE_SINK pactl set-default-sink flypin_test
pactl list short sources | grep -F 'flypin_test.monitor'
if [[ ${FLYPIN_EXCHANGE:-} == long || ${FLYPIN_EXCHANGE:-} == lecture ]]; then
    duration=180
    if [[ $FLYPIN_EXCHANGE == lecture ]]; then duration=2880; fi
    FLYPIN_XVFB_TEST=1 timeout "$duration" xvfb-run -a -s "-screen 0 320x160x24 -noreset -nolisten tcp" \
        python3 -Bu "$(dirname "$0")/verify_resume.py" --child "$1" --drift
    exit
fi
if [[ ${FLYPIN_EXCHANGE:-} == 1 ]]; then
    pactl load-module module-null-sink sink_name=flypin_mic rate=48000
    sleep .6
    timeout 90 xvfb-run -a -s "-screen 0 640x480x24 -noreset -nolisten tcp" python3 -Bu tests/exchange_recordings.py capture artifacts/exchange "$1"
    exit
fi
if [[ -n ${FLYPIN_TOOLBAR_APP:-} ]]; then
    pactl load-module module-null-sink sink_name=flypin_mic rate=48000
    sleep .5
    if [[ ${FLYPIN_BUNDLED_AUDIO:-} == 1 ]]; then
        pactl load-module module-remap-source master=flypin_mic.monitor source_name=flypin_capture
        sleep .6
        pactl set-default-source flypin_capture
        [[ $(pactl get-default-source) == flypin_capture ]]
        if [[ ${FLYPIN_CONTAINER_TEST:-} == 1 ]]; then
            timeout 90 xvfb-run -a python3 -Bu "$(dirname "$0")/verify_linux_bundle.py" "$1" --mix
            exit
        fi
        if [[ ${FLYPIN_APPIMAGE_AUDIO:-} == 1 ]]; then
            timeout 155 python3 -Bu "$(dirname "$0")/../Save/verify_drag.py" --appimage "$FLYPIN_TOOLBAR_APP"
        else
            timeout 155 python3 -B "$(dirname "$0")/../Save/verify_drag.py" "$FLYPIN_TOOLBAR_APP" "$(dirname "$1")" "$(command -v ffmpeg)"
        fi
        exit
    fi
    export FLYPIN_XVFB_CAMERA=1
    timeout 155 python3 -B "$(dirname "$0")/../Save/verify_drag.py" "$FLYPIN_TOOLBAR_APP" "$(dirname "$1")"
    exit
fi
timeout 195 python3 -B "$(dirname "$0")/verify_resume.py" "$1" --audio
