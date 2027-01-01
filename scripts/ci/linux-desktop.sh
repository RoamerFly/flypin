#!/usr/bin/env bash
# GitHub-hosted Ubuntu 24.04 x64, setup-dotnet 10.0.x and setup-python 3.12.
# Local candidate only. Never install FlyPin, mount a package or publish a release.
set -euo pipefail
umask 022
cd "$(dirname "$0")/../.."
if [[ $# != 2 || ! $1 =~ ^[0-9]+\.[0-9]+\.[0-9]+$ || -z $2 || $2 = /* || /$2/ = */../* ]]; then
    echo "Usage: bash scripts/ci/linux-desktop.sh X.Y.Z relative-output" >&2
    exit 2
fi
version=$1
rid=linux-x64
output=$(realpath -m -- "$PWD/$2")
packages="$output/$rid"
evidence="$PWD/artifacts/ci-linux-evidence"
assets="$PWD/artifacts/ci-inputs"
mkdir -p "$evidence" "$assets"
exec > >(tee "$evidence/build.log") 2>&1
if [[ ${GITHUB_ACTIONS:-} != true || $(uname -sm) != 'Linux x86_64' || $EUID = 0 ]]; then
    echo "Use an unprivileged Ubuntu x64 Actions runner" >&2
    exit 2
fi
if [[ $output != "$PWD/"* || -e $packages || -L $packages ]]; then
    echo "Expected a fresh target within the checkout: $packages" >&2
    exit 2
fi
commit=$(git rev-parse --verify HEAD)
work=$(mktemp -d "$RUNNER_TEMP/flypin-linux.XXXXXX")
trap 'rm -rf -- "$work"' EXIT
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true DOTNET_NOLOGO=1
export NUGET_PACKAGES="$work/nuget" PYTHONDONTWRITEBYTECODE=1
unset PYTHONOPTIMIZE
echo "Linux desktop candidate $version $rid $commit"
head -n 1 /etc/os-release
dotnet --version
python3 --version

# Bound a stalled mirror independently of the desktop test's time budget.
if ! sudo timeout --kill-after=10s 100s apt-get -o Acquire::Retries=1 -o Acquire::https::Timeout=20 -o Acquire::http::Timeout=20 update -qq; then
    echo "Retrying the Ubuntu package index once"
    sudo timeout --kill-after=10s 100s apt-get -o Acquire::Retries=1 -o Acquire::https::Timeout=20 -o Acquire::http::Timeout=20 update -qq
fi
sudo apt-get -o Acquire::Retries=3 install -y --no-install-recommends \
    binutils rpm rpm2cpio squashfs-tools pkg-config libpipewire-0.3-dev libspa-0.2-dev \
    libwayland-dev libwayland-bin wayland-protocols xvfb xauth dbus-daemon weston xdotool \
    fonts-noto-cjk fonts-dejavu-core libfontconfig1 libice6 libsm6 libxrandr2 libxi6 \
    libxcursor1 libxcomposite1 libxmu6 libxtst6 libxkbcommon0 libgl1-mesa-dri
command -v rpm2archive
python3 -Bu scripts/ci/fetch_desktop.py "$rid" artifacts/ci-inputs

# Reuse the audited hashes in the offline builders. A changed continuous
# AppImage asset must fail before compilation, even if its URL is unchanged.
python3 -Bu - "$assets" <<'PY'
from pathlib import Path
import sys

sys.path[:0] = ["scripts", "scripts/ci", "prototypes/Save"]
from fetch_desktop import fetch
from build_desktop_linux import ZIG_WHEEL_SHA256
from build_appimage import RUNTIME_SHA256
import stage_clipboard

root = Path(sys.argv[1])
zig = ("https://files.pythonhosted.org/packages/9d/ef/"
       "494f128ea7ec3345850bbd75d2cb7b987006fb5601c37543e8fa83e5e3d4/"
       "ziglang-0.14.1-py3-none-manylinux_2_12_x86_64.manylinux2010_x86_64.musllinux_1_1_x86_64.whl")
runtime = "https://github.com/AppImage/type2-runtime/releases/download/continuous/runtime-x86_64"
for name, url, expected in (
    ("type2-runtime-x86_64", runtime, RUNTIME_SHA256),
    (stage_clipboard.SOURCE, stage_clipboard.URL, stage_clipboard.SHA256),
    ("guard-zig.whl", zig, ZIG_WHEEL_SHA256),
):
    fetch(url, root / name, expected)
    print("SHA256", name, expected)
PY

# Only NuGet.org may populate this fresh cache. The offline publish checks
# original package metadata, SHA-512 and licenses for the selected RID.
for project in Save Recording Host; do
    dotnet restore "prototypes/$project/FlyPin.$project.csproj" --runtime "$rid" \
        --artifacts-path "$work/restore" --source https://api.nuget.org/v3/index.json \
        -p:NuGetAudit=false -p:SelfContained=true -p:Configuration=Release -p:Version="$version"
done
python3 -Bu scripts/build_candidate.py --rid "$rid" --version "$version" --commit "$commit" \
    --output "$work/output" --cache "$NUGET_PACKAGES" --assets "$assets" \
    --node-archives "$assets" --ocr "$assets/ocr" --gpl "$assets/FFmpeg-GPL-3.txt" \
    --zig "$assets/guard-zig.whl"
mkdir -p "$output"
mv -T "$work/output/$rid" "$packages"
cp "$packages/candidate.json" "$packages/SHA256SUMS.txt" "$evidence/"
if [[ ${FLYPIN_BUILD_ONLY:-0} == 1 ]]; then
    echo "Native Linux build finished. Previous desktop checks are recorded separately."
    exit 0
fi

# Compare the actual DEB, RPM, portable tarball and managed tarball against
# the AppImage, including executable bits. No FUSE or root is needed.
base="$packages/FlyPin-$version-$rid"
python3 -Bu prototypes/Save/verify_linux_payload.py "$base.AppImage" \
    "$assets/type2-runtime-x86_64" "$packages" "$evidence/payload"
tar -xzf "$base.tar.gz" --no-same-owner -C "$work"
app="$work/flypin/FlyPin.Save"
python3 -Bu - "$work/flypin/env/runtime-manifest.json" "$base-components.zip" <<'PY'
import hashlib
import json
from pathlib import Path
import sys
from zipfile import ZipFile

raw = Path(sys.argv[1]).read_bytes()
files = json.loads(raw)["files"]
manifest = "env/runtime-manifest.json"
with ZipFile(sys.argv[2]) as archive:
    if archive.read(manifest) != raw or sorted(archive.namelist()) != sorted([manifest, *(e["path"] for e in files)]):
        raise ValueError("Repair ZIP and portable manifest differ")
    for entry in files:
        info = archive.getinfo(entry["path"])
        with archive.open(info) as stream:
            if info.file_size != entry["bytes"] or hashlib.file_digest(stream, "sha256").hexdigest() != entry["sha256"]:
                raise ValueError(f"Damaged repair entry {info.filename}")
print("PASS repair ZIP", len(files), "components match the portable manifest")
PY

# Use the Linux CPython 3.12 wheel with XCB support to observe the private
# Weston display. Do not rely on the runner's system Pillow build.
printf '%s\n' 'Pillow==11.3.0 --hash=sha256:676b2815362456b5b3216b4fd5bd89d362100dc6f4945154ff172e206a22c024' \
    | python3 -m pip install --disable-pip-version-check --only-binary=:all: --no-deps \
        --require-hashes --target "$work/pillow" -r /dev/stdin
unset DISPLAY WAYLAND_DISPLAY WAYLAND_SOCKET DBUS_SESSION_BUS_ADDRESS
export HOME="$work/home" XDG_RUNTIME_DIR="$work/runtime" XDG_CONFIG_HOME="$work/config"
export XDG_CACHE_HOME="$work/cache" XDG_DATA_HOME="$work/data" PYTHONPATH="$work/pillow"
mkdir -m 700 "$HOME" "$XDG_RUNTIME_DIR"
seat=(xvfb-run -a -s "-screen 0 1440x900x24 -dpi 96 -nolisten tcp" dbus-run-session --)
XDG_SESSION_TYPE=x11 FLYPIN_PRIVATE_XVFB=1 timeout 90s "${seat[@]}" \
    python3 -Bu prototypes/Save/verify_editing.py "$app" --x11 |& tee "$evidence/x11.log"
# The editor only receives WAYLAND_DISPLAY. The outer Xvfb is used solely
# by Weston and the test observer. This does not test a desktop portal.
FLYPIN_CONTAINER_TEST=1 timeout 60s "${seat[@]}" \
    python3 -Bu prototypes/Save/verify_wayland_render.py "$app" |& tee "$evidence/wayland.log"
echo "PASS Linux package contents, repair ZIP, X11 editing and native Wayland preview"
