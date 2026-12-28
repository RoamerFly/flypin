"""Exercise the Windows worker with a private WinForms target and its owned cover."""
from pathlib import Path
import subprocess as sp
import sys
import uuid
from verify_live_edge import frame, worker, send

exe, fixture = map(Path,sys.argv[1:])
token = uuid.uuid4().hex
with sp.Popen([fixture,token],stdin=sp.PIPE,stdout=sp.PIPE) as target:
    try:
        assert target.stdout.readline().strip()==b"ready"
        def action(name):
            send(target,name)
            assert target.stdout.readline().strip()==b"done"
        with worker(exe,token) as capture:
            for step,size,rgb in [(None,(320,200),(0,255,0)),("move",(320,200),(0,0,255)),
                                  ("resize",(640,400),(255,0,255))]:
                if step:
                    action(step)
                image = frame(capture,"review-frame")
                assert image.size==size and image.getcolors()==[(size[0]*size[1],rgb)],(image.size,image.getextrema())
                print("PASS",step,size,rgb)
            action("minimize")
            send(capture,"review-frame")
            assert not capture.stdout.read(8) and capture.wait(timeout=4)==3
            print("PASS minimized target produced no pixels")
    finally:
        send(target,"end")
        target.wait(timeout=5)
