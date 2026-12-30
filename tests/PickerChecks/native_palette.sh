#!/usr/bin/env bash
# F10-15: never substitute IPlatformSettings or modify the developer desktop.
set -euo pipefail
[[ ${GITHUB_ACTIONS:-} == true && ${RUNNER_ENVIRONMENT:-} == github-hosted &&
   ${GITHUB_RUN_ID:-} =~ ^[0-9]+$ && -d ${RUNNER_TEMP:-} && "$PWD" == "${GITHUB_WORKSPACE:-}" ]] || exit 2
backend=$1
export FLYPIN_REQUIRE_SYSTEM_PALETTE=1
out=artifacts/parity/$backend/looks-look
[[ ! -e "$out" ]]
mkdir -p artifacts/parity
case "$backend" in
  x11|wayland)
    # D-Bus and the settings backend must see the same virtual display and profile.
    if [[ ${2:-} != session ]]; then
      export XDG_RUNTIME_DIR="$(mktemp -d "$RUNNER_TEMP/palette.XXXXXXXX")"
      export XDG_CONFIG_HOME="$XDG_RUNTIME_DIR/config" XDG_CURRENT_DESKTOP=GNOME XDG_SESSION_TYPE="$backend"
      mkdir -p "$XDG_CONFIG_HOME/xdg-desktop-portal"
      printf '[preferred]\ndefault=gtk\n' > "$XDG_CONFIG_HOME/xdg-desktop-portal/portals.conf"
      exec xvfb-run -a -s '-screen 0 1600x1000x24 -dpi 96 -nolisten tcp' dbus-run-session -- bash "$0" "$backend" session
    fi
    if [[ $backend == x11 ]]; then
      export FLYPIN_XVFB=1
      openbox > artifacts/parity/palette-openbox.log 2>&1 &
    else
      weston --backend=headless-backend.so --socket=palette --width=1600 --height=1000 --idle-time=0 --log="$PWD/artifacts/parity/palette-weston.log" &
      for n in {1..90}; do [[ -S "$XDG_RUNTIME_DIR/palette" ]] && break; sleep .1; done
      [[ -S "$XDG_RUNTIME_DIR/palette" ]]
      unset DISPLAY
      export WAYLAND_DISPLAY=palette
      dbus-update-activation-environment WAYLAND_DISPLAY
    fi
    gsettings set org.gnome.desktop.interface color-scheme prefer-dark
    gsettings get org.gnome.desktop.interface color-scheme | grep -q prefer-dark
    result=$(gdbus call --session --dest org.freedesktop.portal.Desktop --object-path /org/freedesktop/portal/desktop --method org.freedesktop.portal.Settings.Read org.freedesktop.appearance color-scheme)
    printf '::notice title=%s desktop::GSettings prefer-dark, Settings.Read %s\n' "$backend" "$result"
    grep -q 'uint32 1' <<< "$result"
    ;;
  osx-x64|osx-arm64)
    [[ $RUNNER_OS == macOS ]]
    original=$(osascript -e 'tell application "System Events" to tell appearance preferences to get dark mode' 2>&1) || {
      printf '::error title=%s appearance::%s\n' "$backend" "$original"
      exit 1
    }
    [[ $original == true || $original == false ]]
    set_appearance() {
      osascript -e "tell application \"System Events\" to tell appearance preferences to set dark mode to $1"
      [[ "$(osascript -e 'tell application "System Events" to tell appearance preferences to get dark mode')" == "$1" ]]
    }
    trap 'set_appearance "$original"' EXIT
    set_appearance true
    cocoa=$(osascript -l JavaScript -e 'ObjC.import("AppKit"); $.NSApplication.sharedApplication.effectiveAppearance.name.js')
    printf '::notice title=%s desktop::System Events dark mode, AppKit=%s, machine=%s\n' "$backend" "$cocoa" "$(uname -m)"
    [[ $cocoa == *Dark* ]]
    ;;
  *) exit 2 ;;
esac
code=0
python3 -Bu tests/PickerChecks/classic_native.py "$backend" looks-look || code=$?
if [[ -f "$out/checks.txt" ]]; then
  echo "::notice title=$backend palette::$(grep 'F10-15' "$out/checks.txt" | tr '\n' ' ')"
fi
[[ $code == 0 ]] && grep -q 'platform=native-dark' "$out/checks.txt" && grep -q 'explicit light persists' "$out/checks.txt" || exit 1
