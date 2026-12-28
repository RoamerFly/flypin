#!/bin/bash
# Use only on a fresh GitHub-hosted runner. The OCR check owns the login pasteboard.
set -euo pipefail
cd "$(dirname "$0")/../.."
if [[ $# != 1 || ${GITHUB_ACTIONS:-} != true || ${RUNNER_ENVIRONMENT:-} != github-hosted ]]; then
    echo 'Use a disposable GitHub-hosted Mac with osx-arm64 or osx-x64' >&2
    exit 2
fi
case "$(uname -s)/$(uname -m)/$1" in
    Darwin/arm64/osx-arm64|Darwin/x86_64/osx-x64) ;;
    *) exit 2 ;;
esac
rid=$1
work=$(mktemp -d "$RUNNER_TEMP/flypin-mac-acceptance.XXXXXX")
trap 'rm -rf -- "$work"' EXIT
unset PYTHONOPTIMIZE
export PYTHONDONTWRITEBYTECODE=1
python3 -m pip install --disable-pip-version-check --only-binary=:all: --no-deps \
    --target "$work/wheels" Pillow==11.3.0 pypdfium2==5.16.0
export PYTHONPATH="$work/wheels"
python3 -Bu scripts/ci/mac_acceptance.py "$rid" "$work"
