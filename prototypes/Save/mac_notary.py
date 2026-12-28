"""Opt-in Apple notarization of a signed Mac app, its standalone host and disk image."""
import json
import os
from pathlib import Path
import re
import subprocess as sp
import sys
import uuid

from package_notices import require
from stage_ocr import digest


def options(mode, signer, submit, profile):
    if not submit and profile is None:
        return None
    require(mode == "build" and signer and submit and isinstance(profile, str) and
            re.fullmatch(r"[^-\s\x00-\x1f][^\x00-\x1f\x7f]{0,127}", profile) and profile == profile.strip(),
            "Explicit notarization requires signed assembly, --submit-to-apple and --notary-profile")
    return Notary(profile)


class Notary:
    def __init__(self, profile):
        self._profile = profile
        self.submissions = []

    def submit(self, package, role):
        require(sys.platform == "darwin" and package.is_file() and not package.is_symlink(),
                "Notarization requires a fresh local Mac product")
        expected = ("managed-code", "disk-image")
        require(len(self.submissions) < 2 and role == expected[len(self.submissions)],
                "Invalid notarization order")
        checksum = digest(package)
        print("Submitting signed FlyPin", role, "to Apple for notarization", flush=True)
        # Never put credentials in the process arguments. Do not copy a Keychain
        # profile name, subprocess arguments or raw tool output to a build log.
        cmd = ["/usr/bin/xcrun", "notarytool", "submit", str(package),
               "--keychain-profile", self._profile, "--wait", "--output-format", "json"]
        try:
            response = sp.run(cmd, capture_output=True, timeout=3600)
        except (OSError, sp.TimeoutExpired):
            raise RuntimeError("Notary tool failed or timed out. Check submission history before retrying.") from None
        try:
            data = json.loads(response.stdout)
            request_id = str(uuid.UUID(data["id"]))
        except (ValueError, KeyError, TypeError, AttributeError):
            raise RuntimeError("Missing notarization receipt. Check Xcode and submission history.") from None
        require(response.returncode == 0 and data.get("status") == "Accepted",
                f"Apple did not accept {role}. Review the notary log for {request_id}")
        self.submissions.append(dict(kind=role, id=request_id, submittedSHA256=checksum, status="Accepted"))
        print("Apple accepted", role, request_id, flush=True)

    @staticmethod
    def validate(path):
        require(sys.platform == "darwin" and path.suffix in (".app", ".dmg"), "Expected a Mac app or disk image")
        sp.run(["/usr/bin/xcrun", "stapler", "validate", str(path)], check=True, timeout=180)

    def staple(self, path):
        require(sys.platform == "darwin" and self.submissions and
                path.suffix == (".app" if len(self.submissions) == 1 else ".dmg"), "No matching receipt")
        sp.run(["/usr/bin/xcrun", "stapler", "staple", str(path)], check=True, timeout=180)
        self.validate(path)

    def application(self, managed: Path, app: Path, archive: Path):
        # The ordinary DMG doesn't contain the managed launcher. Submit a
        # clean signed tree containing both, with no release inputs or profile.
        require(sys.platform == "darwin" and not os.path.lexists(archive) and
                {p.name for p in managed.iterdir()} == {"FlyPin.app", "host", "incoming"} and
                not any((managed / "incoming").iterdir()) and (managed / "host/FlyPin.Host").is_file() and
                not any(p.is_symlink() for p in managed.rglob("*")), "Expected a clean managed installation")
        sp.run(["/usr/bin/ditto", "-c", "-k", "--norsrc", "--keepParent", str(managed), str(archive)],
               check=True, timeout=300)
        self.submit(archive, "managed-code")
        # ZIPs and the standalone launcher cannot themselves be stapled.
        self.staple(app)

    def disk(self, dmg):
        self.submit(dmg, "disk-image")
        self.staple(dmg)

    def report(self, result, rid, version, team):
        require(len(self.submissions) == 2, "Incomplete notarization")
        receipts = dict(schema=1, rid=rid, version=version, team=team, submissions=self.submissions,
                        stapled=["FlyPin.app", "DMG"], standaloneHostStapled=False,
                        sumsSHA256=digest(result / "SHA256SUMS.txt"))
        with (result / "notarization.json").open("x", encoding="utf-8") as output:
            json.dump(receipts, output, indent=2)
            output.write("\n")
