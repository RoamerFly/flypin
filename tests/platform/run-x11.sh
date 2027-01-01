#!/bin/sh
set -eu
cd "$(dirname "$0")"
folder=$(mktemp -d)
trap 'rm -f "$folder/probe"; rmdir "$folder"' EXIT
cc -std=c11 -Wall -Wextra -Werror x11_probe.c -o "$folder/probe" $(pkg-config --libs --cflags x11 xtst xext)
xvfb-run -a -s "-screen 0 1280x720x24 -nolisten tcp" env FLYPIN_XVFB_TEST=1 "$folder/probe"
xvfb-run -a -s "-screen 0 1280x720x24 -nolisten tcp" env GDK_BACKEND=x11 FLYPIN_XVFB_TEST=1 python3 clipboard_probe.py
