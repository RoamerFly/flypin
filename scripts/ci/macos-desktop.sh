#!/bin/bash
# Run in a clean checkout on a native GitHub macOS runner. No signing or upload.
set -euo pipefail
umask 022
cd "$(dirname "$0")/../.."
if [[ $# != 3 || ! "$1" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ || "$2" = /* || "/$2/" = */../* || -z "$2" ]]; then
    echo "Usage: bash scripts/ci/macos-desktop.sh X.Y.Z relative-output osx-{arm64,x64}" >&2
    exit 2
fi
version=$1
output="$PWD/$2"
rid=$3
evidence="$PWD/artifacts/ci-macos-evidence"
mkdir -p "$evidence"
exec > >(tee "$evidence/build.log") 2>&1
case "$(uname -s)/$(uname -m)/$rid" in
    Darwin/arm64/osx-arm64|Darwin/x86_64/osx-x64) ;;
    *) echo "Use the matching native Mac runner for $rid" >&2; exit 2 ;;
esac
if [[ "$(sysctl -in sysctl.proc_translated 2>/dev/null || true)" = 1 ]]; then
    echo "Translated processes cannot provide native architecture evidence" >&2
    exit 2
fi
if [[ -e "$output/$rid" || -L "$output/$rid" ]]; then
    echo "Refusing to replace $output/$rid" >&2
    exit 2
fi

commit=$(git rev-parse --verify HEAD)
work=$(mktemp -d "$RUNNER_TEMP/flypin-macos.XXXXXX")
trap 'rm -rf -- "$work"' EXIT
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true DOTNET_NOLOGO=1
export NUGET_PACKAGES="$work/nuget" PYTHONDONTWRITEBYTECODE=1
unset PYTHONOPTIMIZE
echo "Native unsigned assembly: $version $rid $commit"
sw_vers
xcrun --sdk macosx --show-sdk-version
dotnet --version
python3 -c 'import platform,sys; print(sys.version, platform.machine()); assert platform.machine()==sys.argv[1]' "$(uname -m)"

# Restore the exact RID and self-contained runtime packs from NuGet first.
# The actual publish is offline and checks the package source in .nupkg.metadata.
python3 -Bu scripts/ci/fetch_desktop.py "$rid" artifacts/ci-inputs
for project in Save Recording Host; do
    dotnet restore "prototypes/$project" --runtime "$rid" --artifacts-path "$work/restore" \
        --source https://api.nuget.org/v3/index.json -p:NuGetAudit=false -p:SelfContained=true \
        -p:Configuration=Release -p:Version="$version"
done

candidate=(python3 -Bu scripts/build_candidate.py --version "$version" --rid "$rid" --commit "$commit")
"${candidate[@]}" --output "$work/inputs" --cache "$NUGET_PACKAGES" \
    --assets artifacts/ci-inputs --ocr artifacts/ci-inputs/ocr
kit="$work/inputs/kit-$rid"
read -r digest _ < "$kit/SHA256SUMS.txt"
cp "$kit/input.json" "$evidence/"
# The kit already contains the published programs. This step compiles the
# three native helpers once and verifies the ZIP and mounted DMG on this Mac.
"${candidate[@]}" --output "$work/assembled" --kit "$kit/FlyPin-build-inputs-$version-$rid.zip" \
    --kit-sha256 "$digest"
products="$work/assembled/$rid"
mkdir -p "$output"
mkdir "$output/$rid"
for file in "FlyPin-$version-$rid.zip" "FlyPin-$version-$rid.dmg" \
            "FlyPin-Desktop-$version-$rid-managed.zip" managed-files.sha256 candidate.json SHA256SUMS.txt; do
    mv "$products/$file" "$output/$rid/"
done
cp "$output/$rid/candidate.json" "$evidence/"
if [[ ${FLYPIN_BUILD_ONLY:-0} == 1 ]]; then
    echo "Native Mac build finished. Separate acceptance step selects new or failed cases."
    exit 0
fi

# Exercise the delivered archives, not the publish tree or the loose staging app.
python3 -m pip install --disable-pip-version-check --only-binary=:all: --no-deps \
    --target "$work/image-reader" Pillow==11.3.0
mkdir "$work/home"
HOME="$work/home" PYTHONPATH="$work/image-reader" python3 -Bu scripts/ci/macos_checks.py \
    "$output/$rid" "$work" "$evidence"
