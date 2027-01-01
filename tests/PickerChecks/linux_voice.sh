#!/usr/bin/env bash
set -euo pipefail
[[ $RUNNER_ENVIRONMENT == github-hosted && $GITHUB_ACTIONS == true && $RUNNER_OS == Linux ]]
out=$PWD/artifacts/parity/linux-voice
if [[ $# == 0 ]]; then
  mkdir -p "$out"
  export XDG_RUNTIME_DIR=$(mktemp -d "$RUNNER_TEMP/voice.XXXXXXXX")
  export HOME="$XDG_RUNTIME_DIR" XDG_CONFIG_HOME="$XDG_RUNTIME_DIR/config"
  export LANG=C.UTF-8 XDG_SESSION_TYPE="$SEAT" GDK_BACKEND="$SEAT"
  if [[ $SEAT == x11 ]]; then
    export FLYPIN_XVFB=1
    exec xvfb-run -a -s '-screen 0 1600x1000x24 -dpi 96 -nolisten tcp' dbus-run-session -- bash "$0" session
  fi
  unset DISPLAY
  export WAYLAND_DISPLAY=voice-test
  weston --backend=headless-backend.so --socket=voice-test --width=1600 --height=1000 --idle-time=0 --log="$out/weston.log" &
  for n in {1..90}; do [[ -S "$XDG_RUNTIME_DIR/voice-test" ]] && break; sleep .1; done
  [[ -S "$XDG_RUNTIME_DIR/voice-test" ]]
  exec dbus-run-session -- bash "$0" session
fi
if [[ $SEAT == x11 ]]; then openbox > "$out/openbox.log" 2>&1 & fi
export PULSE_SERVER="unix:$XDG_RUNTIME_DIR/voice"
pulseaudio -n --daemonize=no --exit-idle-time=-1 --disable-shm=yes \
  -L "module-native-protocol-unix socket=$XDG_RUNTIME_DIR/voice auth-anonymous=yes" \
  -L "module-null-sink sink_name=voice rate=22050 channels=1" >"$out/pulse.log" 2>&1 &
pid=$!
trap 'kill "$pid" 2>/dev/null || true' EXIT
for n in {1..60}; do pactl info >/dev/null 2>&1 && break; sleep .1; done
[[ $(pactl list short sinks | cut -f2) == voice ]]
[[ $(pactl list short sources | cut -f2) == voice.monitor ]]
printf 'pcm.!default { type pulse }\nctl.!default { type pulse }\n' >"$HOME/.asoundrc"
/usr/bin/python3 -IBu tests/PickerChecks/linux_voice.py "$out"
