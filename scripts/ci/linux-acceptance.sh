#!/usr/bin/env bash
# Only operate inside ephemeral GitHub-hosted x64 jobs. The host never installs FlyPin.
set -euo pipefail
cd "$(dirname "$0")/../.."
if [[ $# != 1 || $1 != linux-x64 || ${GITHUB_ACTIONS:-} != true || ${RUNNER_ENVIRONMENT:-} != github-hosted ||
      $(uname -sm) != 'Linux x86_64' || $EUID = 0 ]]; then
    echo "Use bash scripts/ci/linux-acceptance.sh linux-x64 on a GitHub-hosted Ubuntu x64 runner" >&2
    exit 2
fi
exec python3 -Bu scripts/ci/linux_acceptance.py
