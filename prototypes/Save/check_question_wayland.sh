#!/usr/bin/env bash
# Simulated xdg-desktop-portal on a private Wayland compositor.
set -euo pipefail
exec /usr/bin/python3 -Bu "$(dirname "$0")/weston_questions.py" "${1:?expected FlyPin.Save path}"
