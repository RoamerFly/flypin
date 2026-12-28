"""Read-only startup offers in a disposable trusted Linux integration package."""
import sys
import json, subprocess, tempfile, tarfile, shutil
from pathlib import Path
if not __debug__:
    raise SystemExit("Assertions are required")
base=Path(sys.argv[1]).resolve()
with tempfile.TemporaryDirectory() as tmp:
    with tarfile.open(base/'FlyPin-internal-linux-x64.tar.gz') as archive:
        archive.extractall(tmp,filter='data')
    root=Path(tmp)/'FlyPin-portable'
    target=root/'incoming'
    def check(label,skip='-',version=''):
        p=subprocess.run([root/'host/FlyPin.Host','--offer',skip],capture_output=True,text=True,timeout=35)
        assert p.stdout.strip()==('OFFER '+version if version else ''),(label,p.stdout,p.stderr)
        if version: assert p.returncode==0
        assert not list(root.glob('unpack-*')) and not (root/'.FlyPin.host-lock').exists()
        print('PASS',label)
    check('missing')
    listing=target/'catalog.json'
    shutil.copyfile(base/'fixtures/windows/catalog.json',listing)
    check('foreign architecture')
    shutil.copytree(base/'fixtures/linux',target,dirs_exist_ok=True)
    data=listing.read_bytes()
    info=json.loads(data)
    s=info['signature']
    info['signature']=('B' if s[0]=='A' else 'A')+s[1:]
    listing.write_text(json.dumps(info))
    check('changed signature')
    listing.write_bytes(data)
    check('valid','-','1.0.1')
    check('ignored','1.0.1')
    check('newer','1.0.0','1.0.1')
    check('bad argument','1.0.X')
