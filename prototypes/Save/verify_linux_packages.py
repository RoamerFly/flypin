"""Exercise local packages in isolated, disposable Docker desktops with networking off."""
import argparse
from pathlib import Path
import subprocess as sp

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = r"""
set -euo pipefail
export LC_ALL=C.UTF-8
head -1 /etc/os-release
test ! -e /opt/flypin
test ! -e /usr/bin/flypin
user=$(id -nu 1000)
home=$(mktemp -d /tmp/flypin-lifecycle.XXXXXX)
chown "$user" "$home"
base="$home/数据 文件"
profile="$base/FlyPin/data"
root=/opt/flypin
exe=/usr/bin/flypin
run() {
    runuser -u "$user" -- env HOME="$home" XDG_DATA_HOME="$base" XDG_CACHE_HOME="$home/.cache" \
        FLYPIN_TEST_PROFILE="$profile" FLYPIN_TEST_PROFILE_WRITE="$write" \
        timeout 80 xvfb-run -a "$exe" "$@" || { cat "$3/failure.txt" 2>/dev/null || true; return 1; }
}
check() {
    local phase="$1" write="$2" result="$home/$1"
    for file in FlyPin.Save env/bin/node env/bin/ffmpeg env/bin/flypin-capture-guard env/recorder/FlyPin.Recording; do
        test -x "$root/$file"
    done
    # The old install and rollback fixtures can predate the GNOME helper.
    case "$phase" in
        upgrade|repaired|portable|moved)
            runuser -u "$user" -- test -x "$root/env/bin/wl-copy"
            test -s "$root/env/bin/libflypin-portal.so"
            ;;
    esac
    run --profile-smoke /fixtures/ocr/table.png "$result"
    test "$(cat "$profile/pause-fullscreen")" = 1
    if [ "$write" = 1 ]; then
        test -s "$result/sample.jpg"
        prior="$result"
    else
        test "$(sed -n 2p "$result/profile.txt")" = "$prior"
        test "$(sed -n 3p "$result/profile.txt")" = .jpg
    fi
    echo "PASS $phase profile $profile"
}
install_version() {
    local folder=$1 version=$2
    if [ "$kind" = deb ]; then
        dpkg -i "$folder/flypin_${version}-1_amd64.deb"
        test "$(dpkg-query -W -f='${Version}' flypin)" = "$version-1"
    else
        rpm -U --oldpackage --replacepkgs "$folder/flypin-$version-1.x86_64.rpm"
        test "$(rpm -q --qf '%{VERSION}-%{RELEASE}' flypin)" = "$version-1"
    fi
    test "$(readlink -f "$exe")" = "$root/FlyPin.Save"
    local desktop=/usr/share/applications/flypin.desktop mime=/usr/share/mime/packages/flypin.xml
    if [ "$folder" = /new ] || [ -e "$mime" ]; then
        grep -Fx 'Exec=/usr/bin/flypin %F' "$desktop"
        grep -F 'pattern="*.flypin"' "$mime"
        local types
        types=$(sed -n 's/^MimeType=//p' "$desktop")
        for type in application/x-flypin image/png image/jpeg image/webp image/bmp image/gif image/tiff image/vnd.microsoft.icon video/mp4 video/webm; do
            [[ ";$types" == *";$type;"* ]]
        done
    else
        # Older install and rollback fixtures predate the shared MIME record.
        grep -Fx 'Exec=/usr/bin/flypin %f' "$desktop"
    fi
    test -s /usr/share/pixmaps/flypin.png
    test ! -e "$root/env/data"
}
record() {
    # Exercise the installed backend, guard and encoder together, as a normal user.
    # The audio fixture creates its own PipeWire session inside the container.
    local archive=""
    if [ "$1" = install ] || [ "$1" = upgrade ]; then archive="$home/session-$1"; fi
    if [ "$mix" = 1 ]; then
        runuser -u "$user" -- env FLYPIN_TEST_SESSION_OUT="$archive" FLYPIN_CONTAINER_TEST=1 FLYPIN_BUNDLED_AUDIO=1 \
            FLYPIN_TOOLBAR_APP="$exe" bash /test/Recording/check_audio.sh "$root"
    else
        runuser -u "$user" -- env FLYPIN_TEST_SESSION_OUT="$archive" FLYPIN_CONTAINER_TEST=1 timeout 90 xvfb-run -a dbus-run-session -- \
            python3 -Bu /test/Recording/verify_linux_bundle.py "$root"
    fi
    echo "PASS $1 recording (mix=$mix)"
}
restore_recording() {
    local options=()
    if [ "$mix" = 1 ]; then options+=(--mix); fi
    runuser -u "$user" -- env FLYPIN_TEST_SESSION_IN="$home/session-$1" FLYPIN_CONTAINER_TEST=1 \
        timeout 60 xvfb-run -a python3 -Bu /test/Recording/verify_linux_bundle.py "$root" "${options[@]}"
    echo "PASS $1 clips restored on $2"
}
recognize() {
    local write=0
    run --code-smoke /fixtures/codes "$home/$1-codes"
    test "$(grep -c '^PASS' "$home/$1-codes/codes.txt")" = 9
    run --table-smoke /fixtures/ocr "$home/$1-tables"
    python3 -B /verify.py "$home/$1-tables"
    runuser -u "$user" -- "$root/env/bin/ffmpeg" -hide_banner -loglevel error -f lavfi -i color=s=64x64 -t 0.2 -c:v libx264 "$home/$1.mp4"
    test -s "$home/$1.mp4"
    echo "PASS $1 packaged OCR, barcode and encoding"
}

same_files() {
    python3 - "$1" "$2" <<'PY'
import difflib, sys
from pathlib import Path
a, b = [Path(p).read_text().splitlines() for p in sys.argv[1:]]
if a != b:
    print(*list(difflib.unified_diff(a, b, n=0))[:15], sep="\n")
    raise SystemExit("Package contents differ")
PY
}
snapshot() {
    (cd "$root"; find . -type f -print0 | sort -z | xargs -0 sha256sum)
}
install_version /old "$first"
snapshot > "$home/original-files"
check install 1
record install
sha256sum "$root/FlyPin.Save.dll" > "$home/old-app"
cat "$home/old-app"
sha256sum "$profile/image-save.xml" "$profile/pause-fullscreen" > "$home/initial"
if [ "$lowspace" = 1 ]; then
    # Restrict only /opt in the ephemeral container. Never fill a host filesystem.
    python3 - <<'PY'
import os
from pathlib import Path
if not any(line.split()[1:3] == ["/opt","tmpfs"] for line in Path("/proc/mounts").read_text().splitlines()):
    raise RuntimeError("Expected private tmpfs at /opt")
stats = os.statvfs("/opt")
amount = stats.f_bavail * stats.f_frsize - (128 << 20)
if not 0 < amount < 700 << 20:
    raise RuntimeError("Unexpected private filesystem capacity")
with open("/opt/reserved", "xb") as output:
    os.posix_fallocate(output.fileno(), 0, amount)
PY
    if [ "$kind" = deb ]; then
        cmd=(dpkg -i "/new/flypin_${second}-1_amd64.deb")
    else
        cmd=(rpm -U "/new/flypin-$second-1.x86_64.rpm")
    fi
    if "${cmd[@]}" > "$home/space.log" 2>&1; then echo "Expected upgrade to fail"; exit 1; fi
    cat "$home/space.log"
    grep -Eiq 'no space left|needs .*more space|not enough (disk )?space' "$home/space.log"
    sha256sum -c "$home/initial"
    sha256sum -c "$home/old-app"
    check lowspace 0
    unlink /opt/reserved
    echo "PASS disk full rejected upgrade, prior application still starts"
fi
if [ "$interrupt" = 1 ]; then
    # Interrupt the package manager while a large bundled component is being
    # unpacked. Do not count a kill before the write or after installation.
    python3 -u - <<'PY'
from pathlib import Path
import os, signal, subprocess as sp, time
version = os.environ["second"]
deb = os.environ["kind"] == "deb"
command = (["dpkg", "-i", f"/new/flypin_{version}-1_amd64.deb"] if deb else
           ["rpm", "-U", f"/new/flypin-{version}-1.x86_64.rpm"])
folder = Path("/opt/flypin/env/bin")
sizes = {name: (folder/name).stat().st_size for name in ("ffmpeg", "node")}
with sp.Popen(command, start_new_session=True) as installer:
    try:
        deadline = time.monotonic() + 90
        while installer.poll() is None:
            if time.monotonic() > deadline:
                raise TimeoutError("No component write observed")
            for path in folder.iterdir():
                match = next((name for name in sizes if path.name.startswith(name) and path.name != name), None)
                if not match:
                    continue
                try:
                    if not 0 < path.stat().st_size < sizes[match]:
                        continue
                    os.killpg(installer.pid, signal.SIGSTOP)
                    size = path.stat().st_size
                except FileNotFoundError:
                    os.killpg(installer.pid, signal.SIGCONT)
                    continue
                if 0 < size < sizes[match]:
                    os.killpg(installer.pid, signal.SIGKILL)
                    if installer.wait(timeout=10) != -signal.SIGKILL:
                        raise RuntimeError("Package manager exited before interruption")
                    print("PASS interrupted", command[0], path, size, "of", sizes[match])
                    break
                os.killpg(installer.pid, signal.SIGCONT)
            else:
                time.sleep(.002)
                continue
            break
        else:
            print("bin entries", list(folder.iterdir()))
            raise RuntimeError("Missed component write")
    finally:
        if installer.poll() is None:
            os.killpg(installer.pid, signal.SIGKILL)
PY
    sha256sum -c "$home/initial"
    if [ "$kind" = deb ]; then
        dpkg-query -W flypin
    else
        rpm -q flypin
        # Lookalikes in the same transaction and unrelated user-owned files
        # must survive. Fixtures stay in this disposable container only.
        pending=("$root"/env/bin/*\;????????)
        stamp=${pending[0]##*;}
        [[ $stamp =~ ^[a-f0-9]{8}$ ]]
        sentinel="$root/env/recorder/FlyPin.Recording.dll;$stamp"
        other="$root/notes;$stamp"
        userfile="$root/env/recorder/FlyPin.Recording;$stamp"
        (set -C; echo "keep" >"$sentinel"; echo "keep" >"$other"; cat "$root/env/recorder/FlyPin.Recording" >"$userfile")
        chown "$user" "$userfile"
        sha256sum "$sentinel" "$other" "$userfile" > "$home/sentinels"
    fi
fi
install_version /new "$second"
if [ -f "$home/sentinels" ]; then
    sha256sum -c "$home/sentinels"
    mv "$sentinel" "$other" "$userfile" "$home/"
    echo "PASS unrelated and user-owned lookalikes preserved"
fi
if sha256sum --status -c "$home/old-app"; then echo "Expected a different editor build"; exit 1; fi
sha256sum "$root/FlyPin.Save.dll"
check upgrade 0
record upgrade
restore_recording install upgrade
snapshot > "$home/upgraded-files"
# Only this networkless, disposable container loses components.
mv "$root/env/bin/node" "$home/original-node"
mv "$root/env/bin/ffmpeg" "$home/original-ffmpeg"
mv "$root/env/bin/wl-copy" "$home/original-wl-copy"
write=0
if run --table-smoke /fixtures/ocr "$home/missing" >"$home/expected-error" 2>&1; then
    echo "Unexpected OCR success without bundled Node"; exit 1
fi
grep -F 'bin/node' "$home/missing/failure.txt"
install_version /new "$second"
snapshot > "$home/repaired-files"
same_files "$home/upgraded-files" "$home/repaired-files"
sha256sum -c "$home/initial"
echo "PASS offline reinstall restored all $(wc -l < "$home/repaired-files") files"
check repaired 0
record repaired
recognize upgraded
install_version /old "$first"
sha256sum -c "$home/old-app"
snapshot > "$home/restored-files"
same_files "$home/original-files" "$home/restored-files"
check rollback 0
record rollback
restore_recording upgrade rollback
if [ "$kind" = deb ]; then dpkg --purge flypin; else rpm -e flypin; fi
for file in /opt/flypin /usr/bin/flypin /usr/share/applications/flypin.desktop /usr/share/mime/packages/flypin.xml /usr/share/pixmaps/flypin.png; do
    test ! -e "$file" && test ! -L "$file" || exit 1
done
sha256sum -c "$home/initial"
echo "PASS $kind uninstall preserved user data"
cd "$home"
runuser -u "$user" -- tar -xzf "/new/FlyPin-$second-linux-x64.tar.gz"
root="$home/flypin"
profile="$root/env/data"
exe="$root/FlyPin.Save"
snapshot > "$home/portable-files"
same_files "$home/upgraded-files" "$home/portable-files"
check portable 1
mv "$root" "$home/移动 目录"
root="$home/移动 目录"
profile="$root/env/data"
exe="$root/FlyPin.Save"
check moved 0
record moved
restore_recording install moved
recognize moved
sha256sum -c "$home/initial"
echo "PASS portable move and installed profile isolation"
"""


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("image")
    parser.add_argument("kind", choices=("deb", "rpm"))
    parser.add_argument("old", type=Path)
    parser.add_argument("new", type=Path)
    parser.add_argument("--mix", action="store_true",
                        help="Use isolated system and microphone tones on images with PipeWire and pacat")
    parser.add_argument("--low-space", action="store_true",
                        help="Test a full private /opt tmpfs while upgrading")
    parser.add_argument("--interrupt", action="store_true",
                        help="Kill only the disposable container's upgrade during a component write, then reinstall")
    parser.add_argument("--first", default="0.0.0")
    parser.add_argument("--second", default="0.0.1")
    args = parser.parse_args()
    cmd = ["docker", "run", "--rm", "--pull=never", "--network=none", "-i", "--user=0",
           "--entrypoint=/bin/bash", "-e", "kind="+args.kind, "-e", "first="+args.first,
           "-e", "second="+args.second, "-e", "interrupt="+str(int(args.interrupt))]
    cmd.extend(["-e", "lowspace="+str(int(args.low_space)), "-e", "mix="+str(int(args.mix))])
    if args.low_space:
        cmd.extend(["--tmpfs", "/opt:rw,exec,nosuid,nodev,mode=0755,size=1152m"])
    for source, dest in [(args.old, "/old"), (args.new, "/new"), (ROOT/"tests/fixtures", "/fixtures"),
                         (ROOT/"prototypes/Recording", "/test/Recording"),
                         (Path(__file__).with_name("verify_toolbar_audio.py"), "/test/Save/verify_toolbar_audio.py"),
                         (Path(__file__).with_name("verify_ocr_table.py"), "/verify.py")]:
        cmd.extend(["-v", f"{source.resolve(strict=True)}:{dest}:ro"])
    sp.run([*cmd, args.image, "-s"], input=SCRIPT, text=True, check=True, timeout=360)
