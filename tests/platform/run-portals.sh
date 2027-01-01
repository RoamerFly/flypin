#!/bin/bash
# Disposable Linux CI sessions only, with no host graphical session attached.
set -euo pipefail
test "${GITHUB_ACTIONS:-}" = true
cd "$(dirname "$0")"
if [[ ${2:-} != session ]]; then
    export XDG_RUNTIME_DIR=$(mktemp -d)
    if [[ ${FLYPIN_SAVE_PROBE:-} == 1 ]]; then
        export XDG_CONFIG_HOME="$XDG_RUNTIME_DIR/config" XDG_DATA_HOME="$XDG_RUNTIME_DIR/data"
        mkdir -p "$XDG_CONFIG_HOME" "$XDG_DATA_HOME/gnome-shell/extensions"
    fi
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
if [[ ${FLYPIN_SAVE_PROBE:-} == 1 ]]; then
    # Headless sessions lack physical pointer input. Nest only the
    # compositor in a private X server to supply focus/keyboard events.
    # Clients still have no DISPLAY and cannot fall back to X11.
    Xvfb -noreset -displayfd 3 -screen 0 1280x720x24 -nolisten tcp 3>"$XDG_RUNTIME_DIR/display" &
    pids+=("$!")
    for i in {1..250}; do test -s "$XDG_RUNTIME_DIR/display" && break; sleep .1; done
    test -s "$XDG_RUNTIME_DIR/display" || { echo "Xvfb did not publish its display"; exit 1; }
    host=:$(cat "$XDG_RUNTIME_DIR/display")
    [[ $host =~ ^:[0-9]+$ ]]
    for i in {1..50}; do
        if DISPLAY=$host xdpyinfo >/dev/null 2>&1; then break; fi
        sleep .1
    done
    export FLYPIN_POINTER_HOST="$host"
fi
if [[ $1 == GNOME ]]; then
    gnome-shell --version
    if [[ ${FLYPIN_SAVE_PROBE:-} == 1 ]]; then
        python -m zipfile -e "$FLYPIN_RULES/pin-above@flypin.zip" "$XDG_DATA_HOME/gnome-shell/extensions/pin-above@flypin"
        gsettings set org.gnome.shell enabled-extensions "['pin-above@flypin']"
        gsettings set org.gnome.shell welcome-dialog-last-shown-version '99.0' || true
        start env DISPLAY="$host" GDK_BACKEND=x11 gnome-shell --nested --wayland --wayland-display "$WAYLAND_DISPLAY"
    else
        start gnome-shell --headless --wayland --virtual-monitor 1280x720 --wayland-display "$WAYLAND_DISPLAY"
    fi
else
    kwin_wayland --version
    if [[ ${FLYPIN_SAVE_PROBE:-} == 1 ]]; then
        # This is a fresh private profile, never overwrite a desktop user's rules.
        test "$XDG_CONFIG_HOME" = "$XDG_RUNTIME_DIR/config"
        { printf '[General]\ncount=1\nrules=FlyPin\n\n'; cat "$FLYPIN_RULES/flypin.kwinrule"; } > "$XDG_CONFIG_HOME/kwinrulesrc"
        start env DISPLAY="$host" kwin_wayland --x11-display "$host" --width 1280 --height 720 --socket "$WAYLAND_DISPLAY"
    else
        start kwin_wayland --virtual --width 1280 --height 720 --socket "$WAYLAND_DISPLAY"
    fi
fi
for attempt in {1..250}; do
    if test -S "$XDG_RUNTIME_DIR/$WAYLAND_DISPLAY"; then break; fi
    sleep 0.1
done
test -S "$XDG_RUNTIME_DIR/$WAYLAND_DISPLAY"
# The nested compositor creates its socket before Shell exports Screenshot.
# Starting the portal too early can leave it without a Screenshot backend.
wait_interface() {
    local service=$1 object=$2 interface=$3
    for _ in {1..80}; do
        if timeout 3 gdbus introspect --session --dest "$service" --object-path "$object" 2>/dev/null |
            grep -F "interface $interface {" >/dev/null; then
            echo "Ready: $interface"
            return
        fi
        sleep .25
    done
    echo "Missing $interface at $service $object" >&2
    return 1
}
if [[ $1 == GNOME ]]; then
    gdbus wait --session --timeout 25 org.gnome.Shell.Screenshot
    wait_interface org.gnome.Shell.Screenshot /org/gnome/Shell/Screenshot org.gnome.Shell.Screenshot
fi
if [[ ${FLYPIN_SAVE_PROBE:-} == 1 ]]; then
    test -z "${DISPLAY:-}"
    cd ../../prototypes/Save
    gdbus wait --session --activate=org.freedesktop.portal.Desktop --timeout 25 org.freedesktop.portal.Desktop
    if [[ $1 == GNOME ]]; then
        wait_interface org.freedesktop.impl.portal.desktop.gnome /org/freedesktop/portal/desktop org.freedesktop.impl.portal.Screenshot
        gnome-extensions info pin-above@flypin || true
        host_window=$(DISPLAY=$host xdotool search --onlyvisible --class 'gnome-shell' | head -1 || true)
        if [[ -z $host_window ]]; then
            host_window=$(DISPLAY=$host xdotool search --onlyvisible --name 'Mutter|GNOME Shell' | head -1 || true)
        fi
        if [[ -n $host_window ]]; then DISPLAY=$host xdotool windowfocus "$host_window"; fi
        DISPLAY=$host xdotool key Escape
        export FLYPIN_TEST_SEAT="$host"
    fi
    DISPLAY=$host xwininfo -root -tree | head -25 || true
    # Keep only clipboard and seat protocol metadata from this synthetic test.
    WAYLAND_DEBUG=client python verify.py bin/Release/net10.0/FlyPin.Save.dll --portal-recovery \
        2> >(grep --line-buffered -E 'wl_(data_(device|source|offer)|keyboard|pointer|surface@.*commit)|set_input_region|set_app_id|Exception|Traceback|Error|Failed' >&2)
    python verify_scroll.py bin/Release/net10.0/FlyPin.Save.dll
    dbus-run-session -- timeout 40 /usr/bin/python3 portal_fixture.py --window dotnet bin/Release/net10.0/FlyPin.Save.dll
    # Leave the system picker unanswered and verify that the client cancels.
    result=$(timeout 22 dotnet bin/Release/net10.0/FlyPin.Save.dll --probe-window-cast 2>&1) || { echo "$result"; exit 1; }
    echo "$result"
    grep -Fxq 'ScreenCast Start' <<<"$result"
    grep -Exq 'cancelled|declined' <<<"$result"
    exit
fi
/usr/bin/python3 wayland_probe.py
gdbus wait --session --activate=org.freedesktop.portal.Desktop --timeout 25 org.freedesktop.portal.Desktop
/usr/bin/python3 -u portal_probe.py
