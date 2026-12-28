"""Exercise the Linux guard and H.264 codec with an isolated older glibc loader."""
import os
from pathlib import Path
import subprocess as sp
import sys
import tempfile


def verify(bundle, sysroot):
    lib = sysroot / "lib/x86_64-linux-gnu"
    loader = lib / "ld-2.28.so"
    libraries = f"{lib}:{sysroot}/usr/lib/x86_64-linux-gnu"
    prefix = [loader, "--inhibit-cache", "--library-path", libraries]
    env = {"LD_BIND_NOW": "1", "LC_ALL": "C"}
    with tempfile.TemporaryDirectory() as tmp:
        for name in ("flypin-capture-guard", "ffmpeg"):
            tool = bundle / "env/bin" / name
            report = sp.check_output([*prefix, "--list", tool], env=env, text=True, timeout=8)
            for line in report.splitlines():
                if " => " in line:
                    target = line.split(" => ")[1].split(" (")[0]
                    if not Path(target).resolve(strict=True).is_relative_to(sysroot):
                        raise RuntimeError(f"Dependency outside sysroot: {line}")
        sp.run([*prefix, bundle / "env/bin/flypin-capture-guard", str(os.getpid()), "/bin/true"],
               check=True, env=env, timeout=8)
        encoder = [*prefix, bundle / "env/bin/ffmpeg", "-nostdin", "-v", "error", "-xerror"]
        clip = Path(tmp) / "blue.mp4"
        sp.run([*encoder, "-f", "lavfi", "-i", "color=c=blue:s=320x160:r=12:d=1",
                "-c:v", "libx264", clip], check=True, env=env, timeout=15)
        data = sp.check_output([*encoder, "-i", clip, "-vf", "scale=1:1,format=rgb24",
                                "-f", "rawvideo", "-"], env=env, timeout=15)
        if len(data) != 36 or min(data[2::3]) < 240 or max(data[::3] + data[1::3]) > 15:
            raise RuntimeError("Expected 12 blue frames")
        print("PASS glibc 2.28 guard and 12 blue H.264 frames with eager symbol binding")


if __name__ == "__main__":
    verify(*(Path(arg).resolve(strict=True) for arg in sys.argv[1:]))
