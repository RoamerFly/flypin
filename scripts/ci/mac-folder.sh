#!/bin/bash
# This single UI case owns the input focus and pasteboard of a disposable Mac.
set -euo pipefail
cd "$(dirname "$0")/../.."
if [[ $# != 1 || ${1:-} != osx-x64 || ${GITHUB_ACTIONS:-} != true ||
      ${RUNNER_ENVIRONMENT:-} != github-hosted || "$(uname -sm)" != "Darwin x86_64" ]]; then
    echo "::error title=FlyPin P06-mac-folder::BLOCKED requires an Intel GitHub-hosted Mac"
    exit 2
fi
unset PYTHONOPTIMIZE
python3 -Bu scripts/ci/mac-folder.py
