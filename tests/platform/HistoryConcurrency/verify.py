"""Multiple writers starting from the same stale snapshot, on a private profile."""
import contextlib
import os
from pathlib import Path
import subprocess as sp
import sys
import tempfile
import time
import xml.etree.ElementTree as ET

def command(path):
    binary = Path(path).resolve(strict=True)
    return ["dotnet",binary] if binary.suffix == ".dll" else [binary]


launch = command(sys.argv[1])
peer = command(sys.argv[2]) if len(sys.argv) == 3 else launch
if peer != launch:
    print("Mixed history clients", launch[-1].name, peer[-1].name)


def wait_for(path,proc):
    for _ in range(1000):
        if path.exists():
            return
        assert proc.poll() is None, proc.returncode
        time.sleep(.015)
    raise TimeoutError(path)


with tempfile.TemporaryDirectory(prefix="FlyPin 历史 ") as temp:
    data = Path(temp)
    xml = data/"image-save.xml"

    def run(arg):
        sp.run([*launch,arg],cwd=data,check=True,timeout=15)

    run("seed")
    seed = xml.read_bytes()
    with sp.Popen([*peer,"reader"],cwd=data) as reader:
        wait_for(data/"reader-ready",reader)
        run("replace")
        assert reader.wait(timeout=10)==0
    assert xml.read_bytes()==seed
    print("PASS concurrent reader waited for replacement and restored history")
    for attempt in range(3):
        xml.write_bytes(seed)
        with contextlib.ExitStack() as cleanup:
            jobs = {}
            for index,name in enumerate(("1","2","3","4","remove")):
                client = peer if (attempt + index) % 2 else launch
                jobs[name] = cleanup.enter_context(sp.Popen([*client,name],cwd=data))
            for name,job in jobs.items():
                wait_for(data/("ready-"+name),job)
            (data/"go").touch()
            for job in jobs.values():
                assert job.wait(timeout=15)==0
        doc = ET.parse(xml)
        favorites = [x.text for x in doc.findall("Favorites/string")]
        recent = [x.text for x in doc.findall("Recent/string")]
        assert sorted(favorites)==sorted(f"{kind}-{i}" for kind in ("legacy","new") for i in range(1,5)),favorites
        assert sorted(recent)==["folder-1","folder-2","folder-3","folder-4","initial"],recent
        assert recent[0]==doc.findtext("LastFolder") and doc.findtext("LastFormat")==".jpg"
        (data/"go").unlink()
        for name in jobs:
            (data/("ready-"+name)).unlink()
    print("PASS 3 x 5 concurrent processes, staged favorites, removal, merged recent folders")

    with sp.Popen([*peer,"hold"],cwd=data) as holder:
        wait_for(data/"held",holder)
        with sp.Popen([*launch,"delayed"],cwd=data) as writer:
            wait_for(data/"waiting",writer)
            time.sleep(.45)
            (data/"release").touch()
            assert holder.wait(timeout=10)==0 and writer.wait(timeout=10)==0
    assert ET.parse(xml).findtext("LastFolder")=="delayed"
    (data/"held").unlink()
    (data/"release").unlink()
    print("PASS delayed writer commits after 450 ms contention")

    with sp.Popen([*peer,"hold"],cwd=data) as holder:
        wait_for(data/"held",holder)
        try:
            run("reject")
        finally:
            (data/"release").touch()
        assert holder.wait(timeout=10)==0
    run("seed")
    assert not list(data.glob("*.tmp"))
    print("PASS busy writer preserved XML and lock reusable")
    (data/"held").unlink()
    (data/"release").unlink()
    before = xml.read_bytes()
    with sp.Popen([*peer,"hold"],cwd=data) as holder:
        wait_for(data/"held",holder)
        holder.kill()
        assert holder.wait(timeout=10)!=0
    assert xml.read_bytes()==before
    run("seed")
    print("PASS interrupted writer released lock, previous XML intact")
    if os.name=="nt":
        xml.chmod(0o444)
        try:
            run("reject")
        finally:
            xml.chmod(0o666)
        print("PASS read-only XML on Windows")
    if os.name=="posix" and os.geteuid()!=0:
        (data/"image-save.xml.lock").unlink()
        data.chmod(0o555)
        try:
            run("reject")
        finally:
            data.chmod(0o755)
        print("PASS read-only data directory")
    xml.write_bytes(b"<ImageSaveHistory><truncated>")
    run("reject")
    print("PASS malformed profile unchanged")
