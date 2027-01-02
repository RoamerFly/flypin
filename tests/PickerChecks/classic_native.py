"""Run just the outstanding desktop probes, each in its own process/profile."""
from pathlib import Path
import os
import subprocess
import sys

display, *suites = sys.argv[1:]
if display not in ("x11", "wayland", "osx-arm64", "osx-x64") or not suites:
    raise SystemExit("Choose platform and explicit cases")
# Keep narrow continuations separate, so a failure never forces a
# completed interaction to run again on the same display server.
groups_35 = {
    "ink-path": ("ink-edit", "polyline,curve,board-path"),
    "ink-text": ("ink-edit", "text,board-text"),
    "ink-badge": ("ink-edit", "badge"),
    "pin-menu-list": ("pin-menu", "image,gif,live,text,color,file"),
    "pin-menu-tools": ("pin-menu", "layers,print,toolbar,grip"),
    "history-page-edit": ("history-page", "roundtrip,draft"),
    "history-page-use": ("history-page", "pin,save,ask"),
    "history-quota": ("history-page", "settings"),
    "history-bound": ("history-window", "bound-retake"),
    "history-open": ("history-window", "open-enter,open-double"),
    "history-range": ("history-window", "range,trash"),
    "history-export": ("history-window", "pdf,png"),
    "arrow-left": ("ink-shapes", "arrow"),
    "shape-board": ("ink-shapes", "board,prefs"),
}
groups_36 = {
    "retake-window-guard": ("baseline-route", "window-guard"),
    "retake-slot": ("baseline-route", "slot"),
    "retake-screen": ("baseline-route", "relocate"),
    "retake-limits": ("baseline-route", "blocked,window"),
    "ocr-edit": ("proofread-route", "shortcut,toolbar"),
    "ocr-options": ("proofread-route", "direct,cancel,corrupt"),
    "ocr-palette": ("proofread-route", "palette"),
    "history-appearance": ("history-window", "appearance"),
    "session-edit": ("pin-session-route", "close,discard,text"),
    "session-limits": ("pin-session-route", "count,global,bytes"),
    "session-reopen": ("pin-session-route", "legacy"),
}
groups_37 = {
    "history-three": ("history-page", "combined"),
    "history-remove": ("history-window", "trash"),
    "history-partial": ("history-window", "png"),
    "history-late": ("history-window", "late"),
    "import-review": ("history-import", "archive,error"),
    "import-stop": ("history-import", "cancel"),
    "grip-boundary": ("grip-band", "band"),
    "grip-deactivate": ("grip-band", "focus"),
    "ocr-policy": ("ocr-preference", "restart,legacy"),
    "ocr-long-editor": ("ocr-preference", "long-review"),
    "ocr-long-direct": ("ocr-preference", "long-direct"),
    "ocr-long-retry": ("ocr-preference", "long-failure"),
}
groups_38 = {
    "desk-escape": ("workbench-route", "desk-abort,tray-abort"),
    "desk-print": ("workbench-route", "tray-print,desk-print"),
    "desk-translate": ("workbench-route", "tray-translate,desk-translate"),
    "desk-cancel": ("workbench-route", "tray-cancel,desk-cancel"),
    "desk-send": ("workbench-route", "workbench"),
    "pin-edge": ("pin-focus", "edge"),
    "pin-order": ("pin-focus", "top"),
    "clip-image": ("pin-focus", "clip-image"),
    "clip-file": ("pin-focus", "clip-file"),
    "clip-multi": ("pin-focus", "clip-multi"),
    "clip-folder": ("pin-focus", "clip-folder"),
    "clip-text": ("pin-focus", "clip-text"),
    "clip-color": ("pin-focus", "clip-color"),
}
groups_39 = {
    "dock-corners": ("toolbar-dock", "northwest,northeast,southwest,southeast,full,thin,spill"),
    "dock-screens": ("toolbar-dock", "west,east,seam,portrait,gap"),
    "ask-selection": ("ask-first", "selection"),
    "ask-connect": ("ask-first", "connect"),
    "ask-rules": ("ask-first", "rules"),
    "language-look": ("workbench-language", "look"),
    "language-translation": ("workbench-language", "translation"),
    "language-formula": ("workbench-language", "formula"),
    **{"residence-"+part: ("tray-residence",part) for part in ("dialogs","exit","optout")},
    "language-layout": ("workbench-language", "layout"),
    "language-drag": ("workbench-language", "drag"),
    "board-divider": ("workbench-layout", "divider,repeat"),
}
groups_42 = {
    "boundary-context": ("question-boundary", "context"),
    "boundary-suffix": ("question-boundary", "suffix"),
    "boundary-ordinary": ("question-boundary", "ordinary"),
    "boundary-stream": ("question-boundary", "stream"),
    "boundary-stop": ("question-boundary", "stop"),
    "boundary-exit": ("question-boundary", "exit"),
    "recording-f8-manual": ("recording-shortcut", "manual"),
    "recording-f8-own": ("recording-shortcut", "own"),
    "recording-f8-temporary": ("recording-shortcut", "temporary"),
    "recording-f8-conflict": ("recording-shortcut", "conflict"),
    "interrupted-layout": ("interrupted-answer", "layout"),
    "interrupted-retry": ("interrupted-answer", "retry"),
    "busy-ink": ("pin-busy", "ink"),
    "busy-drag": ("pin-busy", "drag"),
    "busy-dialog": ("pin-busy", "dialog"),
    "busy-live": ("pin-busy", "live"),
    "transfer-f8": ("preference-transfer", "f8"),
    "transfer-privacy": ("preference-transfer", "privacy"),
}
groups_41 = {
    "transfer-fields": ("preference-transfer", "fields"),
    "transfer-malformed": ("preference-transfer", "malformed"),
    "transfer-days": ("preference-transfer", "days"),
    "control-update": ("control-state", "update"),
    "control-alignment": ("control-state", "alignment"),
    "control-day": ("control-state", "day"),
    "control-night": ("control-state", "night"),
    "connection-settings": ("connection-preset", "settings"),
    "connection-chat": ("connection-preset", "chat"),
    "connection-verify": ("connection-preset", "verify"),
    "connection-reset": ("connection-preset", "reset"),
}
groups_40 = {
    "preferences-apply": ("preference-restart", "apply"),
    "preferences-cancel": ("preference-restart", "cancel"),
    "preferences-close": ("preference-restart", "close"),
    "preferences-fail": ("preference-restart", "fail"),
    "settings-navigation": ("preference-layout", "navigation"),
    "settings-narrow": ("preference-layout", "narrow"),
    "settings-focus": ("preference-layout", "focus"),
    "settings-palette": ("preference-layout", "palette"),
    "chat-frame": ("question-layout", "frame"),
    "chat-history": ("question-layout", "history"),
    "chat-overlap": ("question-layout", "overlap"),
}
groups_43 = {
    "owner-caption": ("scroll-owner", "caption"),
    "owner-center": ("scroll-owner", "center"),
    "owner-edge": ("scroll-owner", "edge"),
    **{"states-" + case: ("toolbar-states", case) for case in ("day","night","history","nested","masked")},
}
groups_44 = {
    **{"translate-"+mode: ("translate-drag",mode) for mode in ("move","cancel")},
    **{"reuse-"+mode: ("scroll-reuse",mode) for mode in ("down","right","moved","lost","cancel","adjust","resize")},
    "legacy-horizontal": ("question-media","legacy-horizontal"),
    "plain-key": ("question-media","plain-key"),
    "plain-click": ("question-media","plain-click"),
    **{"ask-" + case: ("question-media", case) for case in ("long-key","long-click","record-key","record-click")},
    **{"move-" + case: ("ink-move", case) for case in ("overlap","axis","duplicate","boundary")},
    **{"origin-" + case: ("recording-anchor", case) for case in ("move","stale","start")},
    **{"feedback-" + case: ("scroll-feedback", case) for case in ("warning","recover")},
}
groups_45 = {
    **{"options-" + case: ("record-options", case) for case in ("key","click","workbench","readonly")},
    **{"destination-" + case: ("record-destination", case) for case in ("cancel","switch","draft","retry")},
    **{"contour-" + case: ("toolbar-contour", case) for case in ("day","fractional")},
    **{"restore-" + case: ("pin-restore", case) for case in ("tray","groups")},
    "pin-input-unlocked": ("pin-input-x11","unlocked"),
    "pin-input-x11": ("pin-input-x11","underlay"),
}
groups_46 = {
    **{"capture-shared-"+mode: ("portal-bar",mode) for mode in ("standard","narrow","resize")},
    **{"origin-x-bar-" + case: ("x11-bar",case) for case in ("normal","full","narrow")},
    **{"origin-x-" + case: ("record-origin-x11", case) for case in ("move","closed","covered","fresh","native")},
    "scroll-input-x11": ("scroll-input-x11","wheel"),
    "scroll-placement": ("scroll-placement","edges"),
}
groups_47 = {
    **{"pin-" + case: ("pin-list", case) for case in ("list","files")},
    **{"table-" + case: ("table-edits", case) for case in ("multiline","merge")},
    **{"clip-" + case: ("clip-keys", case) for case in ("keys","entry","trim","accent")},
    "flat-output": ("flat-output","share"),
}
groups_48 = {
    **{"card-copy-" + case: ("pin-card-copy", case) for case in ("text","color")},
    **{"code-" + case: ("barcode-routes", case) for case in ("workbench","pin","appearance")},
    "clip-overlay": ("clip-keys","overlay"),
}
groups_50 = {
    **{"table-" + case: ("table-transfer", case) for case in ("copy","files")},
    "pin-open-files": ("pin-media","open"),
    "pin-gif-copy": ("pin-media","gif"),
    **{"clip-output-" + case: ("clip-output", case) for case in ("speed","formats")},
}
groups_51 = {
    "table-direct": ("table-entry", "direct"),
    "table-suffix": ("table-transfer", "suffix"),
    "pin-freeze": ("pin-freeze", "restore"),
    **{"tray-" + case: ("tray-groups", case) for case in ("layout","active")},
    "recording-filters": ("clip-picker", "formats"),
}
groups_52 = {
    **{"table-turn-" + case: ("table-turn",case) for case in ("left","right")},
    **{"table-" + case: ("table-layout", case) for case in ("ruled","unruled","merged")},
}
groups_53 = {
    **{"join-" + case: ("join-flow",case) for case in ("entry","limits")},
    **{"card-save-" + case: ("card-save",case) for case in ("text","color","files")},
    **{"text-review-" + case: ("text-review",case) for case in ("edit","busy","left","right")},
    **{"header-" + case: ("classic-headers",case) for case in ("join","table","text")},
    "text-documents": ("text-documents","files"),
    "pin-text-compare": ("pin-text-compare","compare"),
}
groups_54 = {
    "offer-timer": ("offer-timer","idle"),
    "update-tray": ("update-entry","tray"),
    "update-about": ("update-entry","about"),
    "translation-pinned": ("translation-pin","copy"),
    "translation-language": ("translation-default","language"),
}
groups_55 = {
    **{"sample-"+key: ("sample-color",key) for key in ("hex","rgb","nudge","guide")},
    **{"controls-"+key: ("ink-controls",key) for key in ("text","mosaic")},
    **{"looks-"+key: ("look-help",key) for key in ("look","help")},
    **{"edges-"+key: ("pin-edges",key) for key in ("glow","edge","return")},
}
groups_56 = {
    "mosaic-parity": ("mosaic-parity", "diagonal,alpha"),
    "glow-toggle": ("pin-detail", "06"),
    "picker-detail": ("picker-detail", "guides,keys,board,save"),
    "pin-editor-keys": ("pin-editor-keys", "effects,window"),
    "pin-square": ("pin-editor-keys", "square"),
    "recognition-layout": ("recognition-layout", "grid,preview,options"),
    "clip-banner": ("clip-keys", "banner"),
    "preference-color": ("preference-color", "dialog"),
    "ordinary-inbox": ("local-offer", "portable"),
    **{"bar-"+key: ("toolbar-matrix", key) for key in ("active","menu","hover","captions")},
    **{"paste-"+key: ("ask-paste", key) for key in ("text","image","multiline","busy")},
    **{"provider-"+key: ("translate-profiles", key) for key in ("youdao","custom","restart","remove")},
    **{"catalog-"+key: ("startup-source-win", key)
       for key in ("entry","not-found","timeout","versions","manual","manual-timeout")},
}
migrations = {"migration-"+name: ("profile-return", name) for name in ("paths", "cancel", "restart")}
media_followup = {
    **{"join-pages-"+name: ("scroll-finish", "22-"+name[0]) for name in ("horizontal", "vertical")},
    **{"repair-link-"+name: ("repair-link", name) for name in ("resume", "cancel", "invalid", "bundle")},
    **{"repair-return-"+name: ("repair-return", name) for name in ("reject", "ocr", "record", "close")},
    **{"versions-"+name: ("windows-update", name) for name in ("transfer", "installed")},
    **{"lesson-launch-"+name: ("lesson-launch-win", name) for name in ("tray", "workbench")},
    **{"cleanup-"+name: ("record-cleanup", name) for name in ("save", "discard", "recover")},
}
delayed = {"delay-"+name:("delayed-route",name) for name in ("cancel","direct","staged","negative")}
remember = {"ask-"+name:("ask-remember",name) for name in ("session","restart","denied","compat")}
ink_x = {"ink-x-"+mode:("record-pens",mode) for mode in ("overlay","tools")}
if display.startswith("osx-"):
    ink_x = {"ink-mac-"+mode:("record-pens",mode) for mode in ("overlay","tools")}
    ink_x.update({"capture-origin-mac-"+mode:("record-origin-mac",mode)
                  for mode in ("move","closed","covered","fresh")})
    ink_x["capture-mac-missing-mic"] = ("mac-missing-mic","isolated")
    ink_x.update({"mac-repair-"+part:("mac-repair-rescan",part) for part in ("ocr","ffmpeg","worker")})
    ink_x["controls-ime-mac"] = ("ink-controls","mac-ime")
    ink_x["camera-rescan-mac"] = ("camera-rescan","native")
    ink_x.update({"fields-mac-"+part:("mac-fields",part) for part in ("note","save","draft","result")})
    ink_x["ink-mac-cues"] = ("mac-cues","native")
    ink_x.update({"capture-mac-bar-"+mode:("mac-bar",mode) for mode in ("normal","full","narrow")})
subsets = {**ink_x, **remember, **delayed, **media_followup, **migrations, **groups_35, **groups_36, **groups_37, **groups_38, **groups_39, **groups_40, **groups_41, **groups_42, **groups_43, **groups_44, **groups_45, **groups_46, **groups_47, **groups_48, **groups_50, **groups_51, **groups_52, **groups_53, **groups_54, **groups_55, **groups_56}
if not set(suites) <= {"record-question","device-choice","capture-x11-encoder","capture-x11-layout","capture-x11-encoder-quick","capture-x11-layout-quick","ink-x-cues","capture-pauses-monitor","capture-pauses-switch","capture-missing-pactl","capture-missing-pacat","capture-pauses","capture-pauses-mic","capture-pauses-both","capture-pauses-silent","capture-retake","capture-quick","capture-quick-output","ocr-seams","record-stop","profile-fault","pin-busy","interrupted-answer","recording-shortcut","question-boundary","connection-preset","control-state","reset-preference","preference-transfer","preference-layout","question-layout","preference-restart","editor-appearance","workbench-language","ask-first","workbench-preview","toolbar-dock","toolbar-style","workbench-layout","pin-focus","workbench-route","selection-label","ocr-preference","history-import","grip-band","pin-session-route","baseline-route","proofread-route",*subsets,"history-window","ink-edit","pin-menu","history-page","scroll-mac","scroll-restart","scroll-trim","scroll-auto","scroll-pointer","scroll-keys","review-threshold","review-repeat","review-dispatch","print-preview","review-outputs","pin-transform","ink-mask","scroll-motion","ink-shapes","scroll-control","scroll-view","scroll-output","scroll-return","portal-preview","large-wide","large-area","ink-undo","pin-state","scroll-state","quick-route","save-look","relink-place","save-transform","size-preview","format-files","save-path","layout-long","save-crop","save-retry","question-capture","selection-exit","explicit-save","marked-handoff","tray-delivery","x11-flow","modal-retake","nested-cursor","shortcut-life","glyphs","upgrade-release","ratios","captions","edges","canvas","masks","translation-edge", "export-retry", "export-blocked", "device-options", "recording-folders", "scroll-recall", "customize", "outline", "nested", "scroll-finish", "text-delivery", "pin-offset", "mouse", "recall", "retention", "region-tools", "settings-detail", "pin-detail", "details", "scroll-behavior", "history-admin", "tiff", "keys", "toolbar", "archive", "quick", "base", "access", "workbench", "save-layout", "pin", "scroll", "history", "tray", "cards"}:
    raise SystemExit("Unknown interaction case")

root = Path("artifacts/parity").resolve() / display
root.mkdir(parents=True, exist_ok=True)
target = Path("artifacts/checks/bin/FlyPin.Save/release/FlyPin.Save.dll").resolve()
if not target.is_file():
    raise SystemExit("Interaction target missing")
failed = []
for case in suites:
    directory = root / case
    env = dict(os.environ, FLYPIN_CHECK_INCREMENT=case)
    if case in subsets:
        increment, subset = subsets[case]
        env["FLYPIN_CHECK_INCREMENT"] = increment
        env["FLYPIN_" + increment.upper().replace("-", "_")] = subset
    if case in ("scroll-control","scroll-view","scroll-output","scroll-return","portal-preview"):
        groups = {"scroll-control":"axis,restart", "scroll-view":"preview,edge",
                  "scroll-output":"pdf-v,pdf-h,output,save,quick",
                  "scroll-return":"pin-retry,save-return,actions-return", "portal-preview":"portal-preview,portal-edge"}
        env.update(FLYPIN_CHECK_INCREMENT="scroll-state", FLYPIN_SCROLL_STATE=groups[case])
    if case=="scroll-mac":
        env.update(FLYPIN_CHECK_INCREMENT="scroll-state",
                   FLYPIN_SCROLL_STATE="restart-copy,copy-only,pin-deliver,save-return,actions-return,save,quick")
    if case=="scroll-restart":
        env.update(FLYPIN_CHECK_INCREMENT="scroll-state", FLYPIN_SCROLL_STATE="restart")
    if case in ("scroll-trim","scroll-auto","scroll-pointer","scroll-keys"):
        modes = {"scroll-trim":"trim-v,trim-h,cover", "scroll-auto":"auto-v,auto-h",
                 "scroll-pointer":"portal-pointer" if display=="wayland" else "pointer-v,pointer-h,fresh-pointer",
                 "scroll-keys":"keys-off,keys-on,keys-copy"}
        env.update(FLYPIN_CHECK_INCREMENT="scroll-motion", FLYPIN_SCROLL_MOTION=modes[case])
    if case in ("review-threshold","review-repeat","review-dispatch","print-preview"):
        env.update(FLYPIN_CHECK_INCREMENT="review-outputs", FLYPIN_REVIEW_OUTPUTS=case.split("-")[1])
    if case in ("large-wide","large-area"):
        env.update(FLYPIN_CHECK_INCREMENT="large-memory", FLYPIN_LARGE_CASES=case.split("-")[1])
    if case == "translation-edge":
        env.update(FLYPIN_CHECK_INCREMENT="text-delivery", FLYPIN_TEXT_PART="edge")
    if case == "export-blocked":
        env.update(FLYPIN_CHECK_INCREMENT="export-retry", FLYPIN_CHECK_EXPORT_BLOCKED="1")
    if case.startswith("join-pages-"):
        env["FLYPIN_SCROLL_CASES"] = env.pop("FLYPIN_SCROLL_FINISH")
    if case == "scroll-recall":
        env.update(FLYPIN_CHECK_INCREMENT="scroll-finish", FLYPIN_SCROLL_CASES="17")
    if case in ("glow-toggle", "pin-offset"):
        env.update(FLYPIN_CHECK_INCREMENT="pin-detail", FLYPIN_PIN_CASES="06" if case=="glow-toggle" else "07")
    if case == "tiff":
        env["FLYPIN_TIFF_CASE"] = str(Path("artifacts/tiff-fixture").resolve(strict=True))
    probe = None
    try:
        command = ["dotnet", str(target), str(directory)]
        if case=="ask-restart":
            env["FLYPIN_FIXTURE_STORE"]="hosted"
            if display in ("x11","wayland"):
                command=["/usr/bin/python3","-IBu",str(Path(__file__).with_name("private_keyring.py")),*command]
        if display.startswith("osx-") and case=="capture-mac-missing-mic":
            command = [sys.executable,"-I","-B","-u",str(Path(__file__).with_name("mac_missing_mic.py")),*command]
        elif display.startswith("osx-") and case.startswith(("capture-pauses","capture-origin-mac-")):
            command = [sys.executable,"-I","-B","-u",str(Path(__file__).with_name("mac_pause_audio.py")),*command]
        elif case.startswith(("capture-pauses","capture-missing-")):
            command = ["/usr/bin/python3","-IBu",str(Path(__file__).with_name("record_pause_audio.py")),*command]
        if display == "x11" and case.startswith("residence-"):
            command = ["/usr/bin/python3", "-IBu", str(Path(__file__).with_name("tray_residence.py")), *command]
        if case=="controls-ime-mac" or case.startswith("fields-mac-"):
            if os.getenv("RUNNER_ENVIRONMENT")!="github-hosted" or not display.startswith("osx-"):
                raise RuntimeError("Hosted Mac required")
            helper=directory.parent/"read-input-state"
            subprocess.run(["xcrun","clang","-fobjc-arc","-framework","Carbon","-framework","Foundation",
                            Path(__file__).with_name("mac_input_state.m"),"-o",helper],timeout=45,check=True)
            def keyboard_state():
                return subprocess.check_output([helper],timeout=8,env=env,text=True).splitlines()
            original_sources=keyboard_state()
            env["FLYPIN_VERIFY_TIS"]="external"
        probe = subprocess.run(command, timeout=325 if case=="ocr-seams" else 51, env=env)
        if case=="controls-ime-mac" or case.startswith("fields-mac-"):
            restored=keyboard_state()
            if restored!=original_sources:
                raise RuntimeError(f"New TIS process changed keyboard or enabled set: {original_sources[0]} to {restored[0]}, "
                                   f"added {set(restored)-set(original_sources)} removed {set(original_sources)-set(restored)}")
            print(f"::notice title={display} TIS::current keyboard and all {len(restored)-1} enabled sources equal in new processes")
        report = (directory / "checks.txt").read_text(encoding="utf-8").splitlines()
        if probe.returncode != 0 or report[-1:] != ["PASS"]:
            raise RuntimeError("probe returned " + str(probe.returncode))
    except (OSError, RuntimeError, subprocess.TimeoutExpired) as error:
        failed.append(case)
        status = directory / "checks.txt"
        if status.is_file():
            progress = status.read_text(encoding="utf-8").splitlines()
            print(f"::notice title={display} {case} progress::{len(progress)} checks, last {progress[-1:]}")
        trace = directory / "steps.txt"
        if trace.is_file():
            last = trace.read_text(encoding="utf-8").splitlines()[-2:]
            print(f"::notice title={display} {case} trace::{last}")
        detail = directory / "error.txt"
        reason = str(error)
        if probe is not None and probe.returncode != 0:
            reason = f"exit {probe.returncode}, " + reason
        if detail.is_file():
            reason = " / ".join(detail.read_text(encoding="utf-8").splitlines()[:3])
        print(f"::error title={display} {case}::{reason[:690].replace('%','%25')}")
        continue
    peak = next((item for item in report if "export_peak_bytes=" in item), "")
    if case in ("capture-x11-encoder","capture-x11-layout","capture-x11-encoder-quick","capture-x11-layout-quick"):
        peak=" / ".join(s for s in report if s.startswith("F09-15 "))
    if case=="camera-rescan-mac":
        peak=" / ".join(s for s in report if s.startswith("F09-08 "))
    if case=="controls-ime-mac":
        peak=" / ".join(s for s in report if s.startswith("F02-09 "))
    if case.startswith("fields-mac-"):
        peak=" / ".join(s for s in report if s.startswith("F10-26 "))
    if case=="retake-window-guard":
        peak=" / ".join(s for s in report if s.startswith("F05-18 "))
    if case.startswith("capture-pauses") or case in ("capture-retake","capture-quick","capture-quick-output"):
        peak = " / ".join(s for s in report if s.startswith(("F09-06 toggles", "F09-10 decoded", "decoded ", "F09-17 H264", "F09-17 cancel","F09-11 old take","F09-09 close")))
    if case in ("translate-move","translate-cancel"):
        peak = " / ".join(s for s in report if "F08-01" in s)
    if case.startswith("reuse-"):
        peak = " / ".join(s for s in report if "F06-02" in s)
    if case.startswith("capture-missing-"):
        peak = " / ".join(s for s in report if "F09-06" in s)
    if case=="capture-mac-missing-mic":
        peak = " / ".join(s for s in report if s.startswith("F09-06"))
    elif case.startswith("mac-repair-"):
        peak = " / ".join(s for s in report if s.startswith("F11-08"))
    elif case.startswith(("capture-mac-bar-","origin-x-bar-","capture-shared-")):
        peak = " / ".join(s for s in report if "F09-09" in s or "F09-15" in s)
    elif case.startswith("capture-origin-mac-"):
        peak = " / ".join(s for s in report if s.startswith("F09-04"))
    elif case in ink_x or case=="ink-x-cues":
        peak = " / ".join(s for s in report if "F09-1" in s)
    if case in remember:
        peak = " / ".join(s for s in report if "F08-20" in s)
    if case in delayed:
        peak = " / ".join(s for s in report if "F01-32" in s)
    if case == "portal-preview":
        peak = " / ".join(s for s in report if "F06-06" in s)
    if case == "legacy-horizontal":
        peak = " / ".join(s for s in report if "F01-29 legacy horizontal" in s)
    if case.startswith("residence-"):
        peak = " / ".join(s for s in report if s.startswith(("native close", "F10-04")))
    if case == "ocr-seams":
        lines = (directory / "summary.txt").read_text(encoding="utf-8").splitlines()
        if len(lines) != 5 or not all("exact=True" in line for line in lines[:4]) or lines[-1] != "Blank, cancel and cleanup PASS":
            raise RuntimeError("Incomplete long OCR output")
        peak = " | ".join(lines)
    if case.startswith("join-pages-"):
        from scroll_pixels import verify_join
        try:
            axis = case.removeprefix("join-pages-")
            checks = (directory / "scroll-finish.txt").read_text(encoding="utf-8").splitlines()
            assert len(checks) == 4 and all(line.startswith("PASS F06-22-"+axis[0]) for line in checks)
            peak = verify_join(directory, axis)
        except Exception as error:
            failed.append(case)
            print(f"::error title={display} {case}::PDF verification {error!r}")
            continue
    print(f"::notice title={display} {case}::PASS {peak}".rstrip())
if failed:
    raise SystemExit(", ".join(failed))
