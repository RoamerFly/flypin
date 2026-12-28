"""Exercise the original Actions packages, using fresh offline containers for each distro."""
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess as sp
import time

ROOT = Path(__file__).resolve().parents[2]
PACKAGES = ROOT / "artifacts/ci-desktop/linux-x64"
EVIDENCE = ROOT / "artifacts/acceptance/linux-x64"

# The build context is empty. Only distribution dependencies are installed online.
# Containers executing any candidate code have no external network or host display.
IMAGES = {
    "deb": """FROM debian:trixie-slim
RUN apt-get -o Acquire::Retries=2 update -qq && DEBIAN_FRONTEND=noninteractive \
    apt-get -o Acquire::Retries=2 install -y --no-install-recommends \
    libgcc-s1 libstdc++6 zlib1g libicu76 libssl3t64 libfontconfig1 libx11-6 libxext6 \
    libxrender1 libxrandr2 libxfixes3 libxcomposite1 libxmu6 libxcb1 libxi6 libxcursor1 \
    libsm6 libice6 libwayland-client0 libxkbcommon0 libxtst6 libx11-xcb1 \
    xvfb xauth xdotool x11-utils xclip dbus dbus-bin dbus-daemon python3-pil fonts-dejavu-core \
    sway swaybg pipewire-bin xdg-desktop-portal xdg-desktop-portal-gtk xdg-desktop-portal-wlr \
    slurp grim libglib2.0-bin procps libspa-0.2-modules libpipewire-0.3-modules \
    poppler-utils python3-gi gir1.2-gtk-3.0 util-linux passwd diffutils && \
    install -d -m1777 /tmp/.X11-unix && useradd -m tester
""",
    "rpm": """FROM registry.fedoraproject.org/fedora:44
RUN dnf -y --setopt=install_weak_deps=False --setopt=max_parallel_downloads=8 install \
    python3 python3-pillow xorg-x11-server-Xvfb xorg-x11-xauth xdotool dbus-daemon libicu \
    fontconfig libX11 libXrandr libXi libXcursor libSM libICE libXtst libXext libXrender \
    libXfixes libxcb libX11-xcb dejavu-sans-fonts libXcomposite libXmu libwayland-client \
    libxkbcommon libstdc++ libgcc openssl-libs 'libz.so.1()(64bit)' util-linux shadow-utils diffutils \
    && install -d -m1777 /tmp/.X11-unix && useradd -m tester && command -v runuser
""",
}

CASES = {
    "deb-ocr": "F07-B offline OCR, merged cells, edits, TSV and XLSX",
    "deb-codes": "F07-C eight barcode fixtures, pinned QR and blank image",
    "deb-paste": "F07-A four OCR fixtures, corrected bilingual paste into GTK",
    "deb-pins": "F02/F04 layered annotation round trip and original image integrity",
    "deb-review": "F05 archived comparison, ignore mask, batch export and PDF",
    "deb-conflict": "F01-C/F03-B conflict dialog F1 clipboard pixels and cancellation",
    "deb-portal": "F08 real wlr Screenshot cancel and retry in isolated Sway",
    "deb-life": "F11/F12 Debian profile, missing components, repair and purge",
    "rpm-record": "F09/F11 Fedora X11 recording, pause, resume and MP4 frame verification",
    "rpm-formats": "F03-C Fedora five quick formats and six normal formats",
    "rpm-life": "F11/F12 Fedora profile, missing components, repair and uninstall",
}


def error_notice(case, log):
    # Only container output from generated inputs. Escape data for Actions.
    detail = re.findall(r"^FLYPIN_PORTAL_FAILURE (.+)$", log, re.M)
    fragment = detail[-1][:640] if detail else " / ".join(line.strip()[:200] for line in log.splitlines()[-5:])
    brief = fragment[-650:].replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")
    print(f"::error title=FlyPin {case}::FAIL {brief}", flush=True)


def execute(args, log, seconds, stdin=None):
    return sp.run(args, cwd=ROOT, stdout=log, stderr=sp.STDOUT, timeout=seconds,
                  input=stdin, text=True, check=False).returncode


def exercise(kind, selected):
    name = "flypin-check-" + kind
    archive, = PACKAGES.glob(f"*.{kind}")
    with archive.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    print(f"{archive.name} {digest}", flush=True)
    expected, = [line.split()[0] for line in (PACKAGES/"SHA256SUMS.txt").read_text().splitlines()
                 if line.split()[-1].lstrip("*") == archive.name]
    if digest != expected:
        raise RuntimeError("Installed artifact does not match its build manifest")
    build = EVIDENCE / f"{kind}-image.log"
    ref = f"{name}:{os.environ['GITHUB_RUN_ID']}"
    with build.open("w") as log:
        rc = execute(["docker", "build", "--progress=plain", "-t", ref, "-"], log, 420, IMAGES[kind])
    if rc:
        error_notice(kind + "-image", build.read_text(errors="replace"))
        raise RuntimeError(f"{kind} image build exited {rc}")
    image = sp.check_output(["docker", "image", "inspect", "--format={{.Id}}", ref], text=True).strip()
    args = ["docker", "run", "--rm", "--pull=never", "--network=none", "--user=0",
            "--entrypoint=/bin/bash", "--shm-size=512m", "--name", f"{name}-{os.environ['GITHUB_RUN_ID']}"]
    for source, path in [(archive, "/fixture/package." + kind),
                         (ROOT / "tests/fixtures", "/suite/tests/fixtures"),
                         (ROOT / "prototypes/Save", "/suite/prototypes/Save"),
                         (ROOT / "prototypes/Recording", "/suite/prototypes/Recording"),
                         (ROOT / "scripts/ci/linux-container.sh", "/suite/accept.sh")]:
        args.extend(["--mount", f"type=bind,src={source.resolve(strict=True)},dst={path},readonly"])
    output = EVIDENCE / f"{kind}.log"
    with output.open("w") as log:
        rc = execute([*args, image, "/suite/accept.sh", kind, *selected], log, 840)
    log = output.read_text(errors="replace")
    result = {}
    for case in selected:
        matches = re.findall(rf"^FLYPIN_CASE {case} (\d+) (\d+)$", log, re.M)
        code, seconds = map(int, matches[0]) if len(matches) == 1 else (None, None)
        result[case] = dict(description=CASES[case], exit=code, seconds=seconds,
                            status="passed" if code == 0 else "failed" if code else "blocked",
                            package=archive.name, sha256=digest, image=image)
        if code == 0:
            print(f"::notice title=FlyPin {case}::PASS {CASES[case]}", flush=True)
        else:
            lines = log.split(f"FLYPIN_START {case}\n")[-1].split(f"FLYPIN_CASE {case} ")[0]
            error_notice(case, lines + f"\nexit {code} container {rc} see {kind}.log")
            print("\n".join("  | " + line for line in lines[-1300:].splitlines()))
    if rc and all(r["status"] == "passed" for r in result.values()):
        raise RuntimeError(f"{kind} container unexpectedly exited {rc}")
    return result


def main():
    if os.getenv("GITHUB_ACTIONS") != "true" or os.getenv("RUNNER_OS") != "Linux":
        raise SystemExit("Only run on Linux Actions workers")
    requested = os.getenv("FLYPIN_CASES", "")
    selected = requested.split(",") if requested else list(CASES)
    if not set(selected) <= CASES.keys() or len(set(selected)) != len(selected):
        raise SystemExit("Unknown or duplicate Linux case")
    EVIDENCE.mkdir(parents=True, exist_ok=True)
    report = {}
    start = time.monotonic()
    with ThreadPoolExecutor(max_workers=2) as pool:
        jobs = {}
        for kind in IMAGES:
            group = [case for case in selected if case.startswith(kind + "-")]
            if group:
                # Destructive repair checks only touch this disposable container and run last.
                group.sort(key=lambda case: case.endswith("-life"))
                jobs[pool.submit(exercise, kind, group)] = (kind, group)
        for job, (kind, group) in jobs.items():
            try:
                report.update(job.result())
            except Exception as error:
                error_notice(kind, str(error)[:420])
                print(repr(error))
                report.update({case: dict(status="blocked", reason=str(error)) for case in group})
            (EVIDENCE / "checks.json").write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n")
    print("Seconds", round(time.monotonic()-start))
    if not all(record["status"] == "passed" for record in report.values()):
        raise SystemExit(1)


if __name__ == "__main__":
    main()
