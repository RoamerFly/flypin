"""Exercise private recovery ownership and restart cleanup on a Unix host."""
import fcntl
import os
from pathlib import Path
import shutil
import signal
import subprocess as sp
import sys
import tempfile
import time
import uuid

from verify_recording_matrix import hashes, env, install_encoder


def verify(package, root):
    app = root/"便携 原型"
    shutil.copytree(package,app)
    encoder = install_encoder(app)
    ledger = app/"env/data/recovery"
    folder = root/"恢复 测试"
    session = folder/(".FlyPin-"+"d"*32)
    session.mkdir(parents=True)
    (session/"session.lock").touch()
    (session/"size.txt").write_text("320x160")
    (session/"format.txt").write_text("ffv1-12-silent")
    name = "clip-000000-0000000240.mkv"
    sp.run([encoder,"-nostdin","-v","error","-f","lavfi","-i","testsrc2=s=320x160:r=12:d=20",
            "-c:v","ffv1",session/name],check=True,timeout=30)
    original = hashes(session)
    command = [app/"FlyPin.Save","--recovery-smoke",folder]

    # Stop only this isolated test process group after real work has begun.
    with sp.Popen(command,env=env,start_new_session=True) as proc:
        try:
            deadline = time.monotonic()+25
            while not any(folder.glob(".recover-*/session.lock")):
                assert proc.poll() is None and time.monotonic()<deadline
                time.sleep(.005)
        finally:
            if proc.poll() is None:
                os.killpg(proc.pid,signal.SIGKILL)
                proc.wait(timeout=8)
    stale, = folder.glob(".recover-*")
    receipt, = ledger.glob("*.work")
    assert (stale/".flypin-recovery").read_bytes()==receipt.read_bytes()
    assert hashes(session)==original and not list(folder.glob("*.mp4"))
    print("PASS interrupted real restore left paired marker and receipt")

    def replica():
        key = uuid.uuid4().hex
        dest = folder/(".recover-"+key)
        dest.mkdir()
        tag = uuid.uuid4().hex
        (dest/".flypin-recovery").write_text(tag)
        (dest/"session.lock").touch()
        shutil.copyfile(session/"size.txt",dest/"size.txt")
        (ledger/(receipt.name.split("-")[0]+"-"+key+".work")).write_text(tag)
        return dest

    # Small fixtures use the same source fingerprint, each with its own receipt.
    busy, foreign, mismatch, modified, link, rootlink, prefix = [replica() for _ in range(7)]
    (foreign/"笔记.txt").write_text("用户文件")
    (mismatch/".flypin-recovery").write_text(uuid.uuid4().hex)
    (modified/"size.txt").write_text("999x999")
    external = root/"another folder"
    rootlink.rename(external)
    rootlink.symlink_to(external,target_is_directory=True)
    (link/"session.ffconcat").symlink_to(session/name)
    finished = replica()
    (finished/"output.mp4").write_bytes(b"completed export")
    with (session/name).open("rb") as source:
        (prefix/name).write_bytes(source.read(65537))
    protected = [foreign,mismatch,modified,link,rootlink,finished]
    snapshots = {p:hashes(p) for p in protected+[busy]}

    def retry():
        sp.run(command,env=env,check=True,timeout=60)
        assert hashes(session)==original
        assert all(hashes(p)==snapshots[p] for p in protected)
        assert rootlink.is_symlink() and (link/"session.ffconcat").is_symlink()
        assert not any(ledger.glob("*.tmp"))

    # Updating an input makes earlier work ineligible, even at the same path.
    original_time = (session/name).stat().st_mtime_ns
    newer = original_time + 5_000_000_000
    os.utime(session/name,ns=(newer,newer))
    retry()
    assert stale.exists() and prefix.exists() and receipt.exists()
    os.utime(session/name,ns=(original_time,original_time))
    print("PASS changed original timestamp prevents stale cleanup")
    with (busy/"session.lock").open("r+b") as handle:
        fcntl.flock(handle,fcntl.LOCK_EX)
        retry()
        assert not stale.exists() and not prefix.exists() and not receipt.exists()
        assert hashes(busy)==snapshots[busy]
        print("PASS crash and partial copy reclaimed, active lock and six protected fixtures untouched")
    retry()
    assert not busy.exists() and len(list(ledger.glob("*.work")))==len(protected)
    assert set(folder.glob(".recover-*"))==set(protected)
    before = hashes(ledger)
    ledger.chmod(0o555)
    try:
        try:
            (ledger/"cannot-write").touch()
        except PermissionError:
            pass
        else:
            raise AssertionError("Run the read-only profile test as a non-root user")
        retry()
        assert hashes(ledger)==before
    finally:
        ledger.chmod(0o755)
    print("PASS read-only portable profile still allows recovery")
    movies = list(folder.glob("FlyPin_*.mp4"))
    assert len(movies)==4
    for movie in movies:
        frames = sp.check_output([encoder,"-v","error","-xerror","-i",movie,"-vf",
            "scale=1:1,format=gray","-f","rawvideo","-"],timeout=25)
        assert len(frames)==240
    print("PASS released work reclaimed, originals intact, all four exports decoded 240 frames")


if __name__=="__main__":
    if not __debug__:
        sys.exit("Run with assertions enabled")
    with tempfile.TemporaryDirectory(prefix="flypin-reclaim-") as temp:
        verify(Path(sys.argv[1]).resolve(),Path(temp))
