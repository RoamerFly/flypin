#!/usr/bin/env bash
set -euo pipefail
[[ $RUNNER_ENVIRONMENT == github-hosted && $GITHUB_ACTIONS == true && $RUNNER_OS == Linux ]]
out=$PWD/artifacts/parity/linux-print
export CUPS_SERVER=/run/cups/cups.sock
if [[ $# == 0 ]]; then
  mkdir -p "$out"
  trap 'echo "::error::print setup failed at line $LINENO"' ERR
  sudo systemctl start cups
  sudo cupsctl PreserveJobFiles=Yes AccessLogLevel=all
  # Supply a full PPD even on runners without the sample drivers.
  model=$( (sudo lpinfo -m || true) | awk '/Generic PDF Printer|Generic PostScript Printer/ && !found {print $1;found=1}')
  echo "::notice::local model=$model"
  for q in FlyPinDefault FlyPinOther; do
    if ! sudo lpadmin -p "$q" -E -v file:/dev/null -m "${model:-drv:///sample.drv/generic.ppd}" >"$out/setup.log" 2>&1; then
      echo "::notice::$(cat "$out/setup.log")"
      sudo lpadmin -p "$q" -E -v file:/dev/null -m raw 2>&1 | sed 's/^/::notice::/'
    fi
  done
  sudo lpadmin -d FlyPinDefault
  lpstat -t
  export XDG_RUNTIME_DIR=$(mktemp -d "$RUNNER_TEMP/print.XXXXXXXX")
  export XDG_CONFIG_HOME="$XDG_RUNTIME_DIR/config" XDG_CURRENT_DESKTOP=GNOME XDG_SESSION_TYPE="$SEAT"
  export GDK_BACKEND="$SEAT" LANG=C.UTF-8 NO_AT_BRIDGE=0 GTK_MODULES=gail:atk-bridge
  mkdir -p "$XDG_CONFIG_HOME/xdg-desktop-portal"
  printf '[preferred]\ndefault=gtk\n' > "$XDG_CONFIG_HOME/xdg-desktop-portal/portals.conf"
  if [[ $SEAT == x11 ]]; then
    export FLYPIN_XVFB=1
    exec xvfb-run -a -s '-screen 0 1600x1000x24 -dpi 96 -nolisten tcp' dbus-run-session -- bash "$0" session
  fi
  unset DISPLAY
  export WAYLAND_DISPLAY=print-test
  weston --backend=headless-backend.so --socket=print-test --width=1600 --height=1000 --idle-time=0 --log="$out/weston.log" &
  for n in {1..90}; do [[ -S "$XDG_RUNTIME_DIR/print-test" ]] && break; sleep .1; done
  [[ -S "$XDG_RUNTIME_DIR/print-test" ]]
  exec dbus-run-session -- bash "$0" session
fi
if [[ $SEAT == x11 ]]; then openbox > "$out/openbox.log" 2>&1 & fi
gsettings set org.gnome.desktop.interface toolkit-accessibility true
dbus-monitor --session "interface='org.freedesktop.portal.Print'" "interface='org.freedesktop.portal.Request'" > "$out/print.log" &
if ! /usr/bin/python3 -IBu tests/PickerChecks/linux_print.py "$out"; then
  tail -n 20 "$out/print.log"
  exit 1
fi
