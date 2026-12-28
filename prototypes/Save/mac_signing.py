"""Local Developer ID signing for FlyPin test builds. Never uploads or notarizes files."""
from dataclasses import dataclass
from pathlib import Path
import os
import plistlib
import re
import subprocess
import sys
import tempfile

from check_publish import check_native
from package_notices import require

JIT = "com.apple.security.cs.allow-jit"
CAMERA = "com.apple.security.device.camera"
AUDIO = "com.apple.security.device.audio-input"
APP = "app.flypin.desktop"
SIGN = "/usr/bin/codesign"
MAGICS = {bytes.fromhex(value) for value in ("cffaedfe", "cafebabe", "cafebabf")}
APP_TOOLS = {
    "FlyPin.Save": (JIT, CAMERA, AUDIO),
    "createdump": (),
    "env/bin/node": (JIT,),
    "env/bin/ffmpeg": (),
    "env/recorder/createdump": (),
    "env/recorder/FlyPin.Recording": (JIT,),
    "env/recorder/FlyPin.Capture": (),
    "env/recorder/FlyPin.Camera": (CAMERA,),
    "env/recorder/FlyPin.Microphone": (AUDIO,),
}
HOST_TOOLS = {"FlyPin.Host": (JIT,), "createdump": ()}


@dataclass(frozen=True)
class Item:
    path: Path
    identifier: str
    rights: tuple = ()
    bundle: bool = False
    image: bool = False


def plan(root, rid, host=False):
    base = root if host else root / "Contents/MacOS"
    require(root.is_dir() and not root.is_symlink() and base.is_dir(), "Missing signing root")
    tools = HOST_TOOLS if host else APP_TOOLS
    prefix = APP + ".host" if host else APP
    libraries = []
    found = set()
    for path in sorted(root.rglob("*")):
        require(not path.is_symlink(), "Unexpected signing link")
        if path.is_dir():
            continue
        require(path.is_file(), "Unexpected signing item")
        with path.open("rb") as stream:
            native = stream.read(4) in MAGICS
        if not native and path.suffix != ".dylib":
            continue
        require(path.is_relative_to(base), "Native code outside executable folder")
        name = path.relative_to(base).as_posix()
        check_native(path, rid)
        if path.suffix == ".dylib":
            require(path.parent == base or (not host and path.parent == base / "env/recorder"),
                    "Unexpected library folder")
            libraries.append(name)
        else:
            require(name in tools, "Unknown native executable: " + name)
            found.add(name)
    require(found == set(tools), "Incomplete executable set: " + str(sorted(set(tools) - found)))
    require("libcoreclr.dylib" in libraries, "Missing native runtime")
    result = []
    for name in libraries + list(tools):
        if name == "FlyPin.Save":
            continue  # the outer bundle signature covers its main executable
        suffix = name.replace("/", ".")
        require(re.fullmatch(r"[A-Za-z0-9.-]+", suffix), "Invalid code identifier")
        result.append(Item(base / name, prefix + "." + suffix, tools.get(name, ())))
    if not host:
        result.append(Item(root, APP, tools["FlyPin.Save"], bundle=True))
    require(len({item.identifier for item in result}) == len(result), "Duplicate code identifier")
    return result


class DeveloperID:
    def __init__(self, identity, team):
        require(re.fullmatch("[0-9A-Fa-f]{40}", identity or ""), "Expected a signing certificate fingerprint")
        require(re.fullmatch("[A-Z0-9]{10}", team or ""), "Expected a ten-character signing team")
        self.identity = identity
        self.team = team

    def command(self, item, folder):
        args = [SIGN, "--force", "--sign", self.identity, "--timestamp"]
        if not item.image:
            args.extend(["--options", "runtime"])
        if not item.bundle:
            args.extend(["--identifier", item.identifier])
        if item.rights:
            rights = folder / (item.identifier + ".plist")
            rights.write_bytes(plistlib.dumps(dict.fromkeys(item.rights, True)))
            args.extend(["--entitlements", str(rights)])
        return [*args, str(item.path)]

    def verify(self, item):
        require(sys.platform == "darwin", "Verification needs macOS")
        requirement = (f'identifier "{item.identifier}" and anchor apple generic and '
                       f'certificate leaf[subject.OU] = "{self.team}" and '
                       'certificate leaf[field.1.2.840.113635.100.6.1.13] exists')
        if item.bundle:
            subprocess.run([SIGN, "--verify", "--deep", "--strict", "--all-architectures", item.path],
                           check=True, timeout=120)
        subprocess.run([SIGN, "--verify", "--strict", "--all-architectures", "-R=" + requirement, item.path],
                       check=True, timeout=120)
        if item.rights:
            data = subprocess.check_output([SIGN, "--display", "--entitlements", "-", "--xml", item.path], timeout=30)
            require(plistlib.loads(data) == dict.fromkeys(item.rights, True), "Signed entitlements differ")

    def sign(self, items):
        require(sys.platform == "darwin", "Signing needs macOS")
        with tempfile.TemporaryDirectory(prefix="FlyPin-sign-") as tmp:
            for item in items:
                if not item.image and not item.bundle and item.path.suffix != ".dylib":
                    item.path.chmod(0o755)
                subprocess.run(self.command(item, Path(tmp)), check=True, timeout=180)
                self.verify(item)

    def check_host(self, host):
        require(sys.platform == "darwin", "Host check needs macOS")
        subprocess.run([host / "FlyPin.Host", "--check-team", self.team], check=True, timeout=30,
                       cwd=host, env={"PATH": "/usr/bin:/bin", "HOME": os.environ["HOME"]})
