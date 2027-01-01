"""F09-14, paused manual cues on the private Weston PipeWire recording."""
import shutil
import subprocess as sp

import numpy as np
from PIL import Image


def sealed_frames(session,index):
    clip,=session.glob(f"clip-{index:06d}-*.mkv")
    count=int(sp.check_output(["ffprobe","-v","error","-select_streams","v:0","-count_frames",
        "-show_entries","stream=nb_read_frames","-of","csv=p=0",clip],timeout=12))
    assert count>0 and clip.name==f"clip-{index:06d}-{count:010d}.mkv",(clip,count)
    return count


def insert_paused(out,cut,board,canvas,layers,press,click,key,wait,settle,snap,observed):
    def footer(prefix):
        return any(line.startswith("cue footer "+prefix) for line in observed())

    press(board,"ink-left")
    wait(lambda:footer("单击画面插入左键圆环"),"left cue armed")
    key("Escape")
    wait(lambda:footer("420 × 165"),"Esc returned to drawing")
    assert "ink board hidden" not in observed() and not layers()
    snap("cancelled-left")
    press(board,"ink-right")
    wait(lambda:footer("单击画面插入右键圆环"),"right cue armed")
    left,top,right,bottom=canvas
    click(board[0]+round(left+334.5*(right-left)/420),board[1]+round(top+76.5*(bottom-top)/165))
    wait(lambda:footer("已插入 右键 提示"),"paused right cue")
    assert [int(p.stem[4:]) for p in layers()]==[0,cut,cut+6]
    snap("paused-right")

    menu,=[s for s in observed() if s.startswith("cue menu ")]
    x,y=map(int,menu.split()[2:])
    click(board[0]+x,board[1]+y)
    settle(.25)
    key("Down")
    key("Return")
    wait(lambda:"cue selected Ctrl+V" in observed(),"nondefault preset")
    press(board,"ink-key")
    wait(lambda:footer("已插入 Ctrl+V 提示"),"paused Ctrl+V")
    # Let both cues expire in wall time. Neither may expire on the recording clock.
    settle(1.8)
    snap("paused-overlap")
    paths=layers()
    assert [int(p.stem[4:]) for p in paths]==[0,cut,cut+6,cut+15],paths
    images=[]
    for path in paths:
        with Image.open(shutil.copy2(path,out/path.name)) as image:
            assert image.size==(420,165)
            images.append(np.array(image.convert("RGBA")))
    blank,both,cap,end=images
    assert not blank[:,:,3].any() and not end[:,:,3].any()
    ys,xs=np.where(np.all(both==(255,215,0,255),axis=2))
    assert len(xs)>155 and abs(xs.mean()-334)<1 and abs(ys.mean()-76)<1,len(xs)
    assert not cap[:119,:,3].any() and np.array_equal(both[119:],cap[119:])
    assert (cap[125:156,177:242,:3].min(axis=2)>180).sum()>13


def verify_paused(out,movie,cut,second):
    from wayland_record_revoked import timestamps
    target=shutil.copy2(movie,out/movie.name)
    data=sp.check_output(["ffmpeg","-nostdin","-v","error","-xerror","-i",target,
        "-an","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","-"],timeout=18)
    rgb=np.frombuffer(data,np.uint8).reshape(-1,166,420,3)[:,:165]
    assert len(rgb)==cut+second and second>=20,(cut,second,len(rgb))
    pts=timestamps(target,len(rgb))
    ring=rgb[:,58:95,316:353].astype(np.int16)
    gold=(np.abs(ring-(255,215,0)).max(axis=3)<80).sum(axis=(1,2))
    cap=rgb[:,127:155,182:238]
    dark=(cap[:,:,:,1]<140).sum(axis=(1,2))
    white=(cap.min(axis=3)>140).sum(axis=(1,2))
    frames=np.arange(len(rgb))
    expected_ring=(frames>=cut)&(frames<cut+6)
    expected_cap=(frames>=cut)&(frames<cut+15)
    np.savetxt(out/"cue-frames.txt",np.column_stack((frames,pts,gold,dark,white,expected_ring,expected_cap)),
               fmt="%d %.6f %d %d %d %d %d",header="frame pts gold dark white ring_expected cap_expected")
    for f in (cut-1,cut,cut+5,cut+6,cut+14,cut+15):
        Image.fromarray(rgb[f]).save(out/f"boundary-{f}.png")
    assert np.array_equal(gold>75,expected_ring),("gold",cut,gold.tolist())
    assert np.array_equal(dark>410,expected_cap),("keycap",cut,dark.tolist())
    assert np.array_equal(white>7,expected_cap),("glyphs",cut,white.tolist())
    # Outside the two projected regions the approved source is solid green.
    clean=rgb.copy()
    clean[expected_ring,54:100,312:358]=(0,255,0)
    clean[expected_cap,112:165,144:276]=(0,255,0)
    errors=np.abs(clean.astype(np.int16)-np.array([0,255,0],np.int16)).max(axis=(1,2,3))
    assert errors.max()<=32,("unexpected marks",errors.tolist())
    return (f"F09-14 paused manual: Esc cancelled left, {cut}+{second} frames, "
            f"right ring 6 and Ctrl+V 15 from frame {cut}, no early or stale cues")
