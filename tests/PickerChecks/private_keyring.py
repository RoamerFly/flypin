"""F08-20. A new user data directory and session bus for a hosted desktop."""
import os
from pathlib import Path
import secrets
import subprocess as sp
import sys
import tempfile


def main():
    if not (os.getenv("GITHUB_ACTIONS")=="true" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
            and os.getenv("FLYPIN_ASK_REMEMBER")=="restart" and os.getuid()!=0):
        sys.exit("Requires a disposable hosted Linux user")
    if sys.argv[1]!="--private-bus":
        with tempfile.TemporaryDirectory(prefix="flypin-question-",dir=os.environ["RUNNER_TEMP"]) as tmp:
            env=dict(os.environ, HOME=tmp,XDG_DATA_HOME=tmp+"/share",XDG_CONFIG_HOME=tmp+"/config",
                     XDG_CACHE_HOME=tmp+"/cache",GNOME_KEYRING_CONTROL=tmp+"/keyring")
            env.pop("DBUS_SESSION_BUS_ADDRESS",None)
            return sp.run(["dbus-run-session","--",sys.executable,"-IBu",__file__,"--private-bus",*sys.argv[1:]],
                          env=env,timeout=45).returncode
    root=Path.home()
    assert root.parent==Path(os.environ["RUNNER_TEMP"]) and root.name.startswith("flypin-question-")
    folder=root/"keyring"
    folder.mkdir(mode=0o700)
    daemon=["gnome-keyring-daemon","--control-directory="+str(folder),"--components=secrets"]
    sp.run([*daemon,"--unlock"],input=secrets.token_bytes(32).hex().encode(),stdout=sp.DEVNULL,check=True,timeout=5)
    sp.run([*daemon,"--start"],stdout=sp.DEVNULL,check=True,timeout=5)
    # The daemon exits with this private D-Bus session.
    return sp.run(sys.argv[2:],timeout=36).returncode


if __name__=="__main__":
    sys.exit(main())
