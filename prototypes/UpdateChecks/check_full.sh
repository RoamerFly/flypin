#!/bin/sh
# Run from the project root. The mount exists only in the private namespace.
set -eu
ulimit -c 0
if [ "$#" -ne 1 ]; then exit 2; fi
volume=$(mktemp -d /tmp/flypin-space-XXXXXXXX)
trap 'rmdir "$volume"' EXIT
unshare -Ur -m --propagation private sh -ec '
    mount -t tmpfs -o size=1536M,nosuid,nodev,noexec flypin-space "$1"
    "$2" --switch-full "$1"
' sh "$volume" "$1"
