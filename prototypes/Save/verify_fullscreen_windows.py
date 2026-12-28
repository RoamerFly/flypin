"""Exercise the packaged Windows shortcut policy without generating global input."""
import argparse
from pathlib import Path
import shutil
import subprocess as sp
import tempfile

parser = argparse.ArgumentParser()
parser.add_argument("package",type=Path)
parser.add_argument("--f24",action="store_true",help="Use only with FLYPIN_F24_FIXTURE builds")
args=parser.parse_args()
with tempfile.TemporaryDirectory(prefix="FlyPin-fs-") as root:
    app=Path(root)/"全屏 测试"
    shutil.copytree(args.package,app,ignore=shutil.ignore_patterns("env"))
    script=Path(__file__).with_name("fullscreen_windows.ps1").resolve()
    command=["pwsh","-STA","-NoProfile","-NonInteractive","-File",script,app]
    sp.run(command+(["-F24"] if args.f24 else []),cwd=root,check=True,timeout=100)
