"""F11-03. Invoke the extracted Windows OCR worker with only its packaged inputs."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


# Observe the actual bytes returned to the unmodified worker, including
# Emscripten's async WASM load. Never substitute data or redirect a read.
PROBE = r"""
const fs = require('node:fs');
const path = require('node:path');
const {fileURLToPath} = require('node:url');
const {createHash} = require('node:crypto');
const reads = [];
function observed(name, bytes) {
    if (name instanceof URL) name = fileURLToPath(name);
    if (typeof name === 'string')
        reads.push([path.resolve(name), createHash('sha256').update(bytes).digest('hex')]);
    return bytes;
}
const sync = fs.readFileSync, asyncRead = fs.readFile, promise = fs.promises.readFile;
fs.readFileSync = function(name, ...args) {
    return observed(name, sync.call(this, name, ...args));
};
fs.readFile = function(name, ...args) {
    const done = args.pop();
    return asyncRead.call(this, name, ...args, (err, bytes) => {
        if (!err) observed(name, bytes);
        done(err, bytes);
    });
};
fs.promises.readFile = async function(name, ...args) {
    return observed(name, await promise.call(this, name, ...args));
};
process.on('exit', () => {
    const keys = Object.keys(process.env).filter(k => /proxy/i.test(k));
    const trace = {node:process.execPath, entry:process.argv[1], modules:Object.keys(require.cache),
        cwd:process.cwd(), path:process.env.PATH, proxyKeys:keys, reads};
    fs.writeSync(2, '\nFLYPIN_READS ' + JSON.stringify(trace) + '\n');
});
"""


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def main(app, out):
    assert sys.platform == "win32" and os.environ["GITHUB_ACTIONS"] == "true"
    assert os.environ["RUNNER_ENVIRONMENT"] == "github-hosted"
    temp = Path(os.environ["RUNNER_TEMP"]).resolve(strict=True)
    assert app.parent.parent == temp and app.parent.name.startswith("portable-")
    assert app.name == "中文 空格便携版" and not (app/"env/data").exists()
    assert out == Path(os.environ["GITHUB_WORKSPACE"]).resolve()/"artifacts/ci-windows-evidence"
    manifest = json.loads((app/"env/runtime-manifest.json").read_bytes())
    inventory = {app/item["path"]:item["sha256"] for item in manifest["files"]}
    node, ocr = app/"env/bin/node.exe", app/"env/ocr"
    entry, core = ocr/"ocr.cjs", ocr/"tesseract-core-lstm.js"
    wasm = core.with_suffix(".wasm")
    models = [ocr/"models"/(language+".traineddata") for language in ("chi_sim", "eng")]
    packaged = [node, entry, core, wasm, *models]
    for path in packaged:
        assert path.resolve(strict=True) == path and digest(path) == inventory[path], path
    fixture = Path(__file__).with_name("ocr-cell-sample.png")
    assert digest(fixture) == "88eab1fd9a887281b2c961ae18d17a5cc137d7aa8ff834b78617b6c81af54d11"
    report = dict(profile="temporary directories on hosted runner, same account",
                  fixture=digest(fixture), packaged={p.relative_to(app).as_posix():inventory[p] for p in packaged})

    def run(table):
        with tempfile.TemporaryDirectory(dir=temp, prefix="离线 识别-") as directory:
            base = Path(directory)
            home, scratch = base/"profile", base/"temp"
            for folder in (home/"AppData/Roaming", home/"AppData/Local", scratch):
                folder.mkdir(parents=True)
            probe = base/"probe.cjs"
            probe.write_text(PROBE, encoding="utf8")
            image = base/"离线 样图.png"
            shutil.copyfile(fixture, image)
            system = Path(os.environ["SystemRoot"])
            # Start with an allowlist. No PATH tools, NODE_OPTIONS, proxy
            # variables, existing profile data or language caches are inherited.
            env = dict(SystemRoot=str(system), WINDIR=str(system), PATH=str(system/"System32"),
                       USERPROFILE=str(home), HOME=str(home), HOMEDRIVE=home.drive,
                       HOMEPATH=str(home)[len(home.drive):], APPDATA=str(home/"AppData/Roaming"),
                       LOCALAPPDATA=str(home/"AppData/Local"), TEMP=str(scratch), TMP=str(scratch))
            args = [node, "--permission", f"--allow-fs-read={ocr}", f"--allow-fs-read={base}",
                    "--require", probe, entry, image]
            required = [wasm, *models, image]
            if table:
                # Same image, six rectangles and values as isolated_components.py.
                cells = base/"单元格.json"
                cells.write_text(json.dumps([[[180*x,90*y,180,90] for x in range(3)] for y in range(2)]),
                                 encoding="utf8")
                args.append(cells)
                required.append(cells)
            result = subprocess.run(args, env=env, cwd=base, capture_output=True, timeout=45)
            stderr = result.stderr.decode("utf8", errors="replace")
            assert result.returncode == 0, (result.returncode, stderr[-3000:])
            trace, = [json.loads(s.removeprefix("FLYPIN_READS ")) for s in stderr.splitlines()
                      if s.startswith("FLYPIN_READS ")]
            assert Path(trace["node"]) == node and Path(trace["entry"]) == entry
            assert Path(trace["cwd"]) == base and trace["path"] == env["PATH"] and not trace["proxyKeys"]
            assert set(map(Path, trace["modules"])) == {entry, core, probe}, trace["modules"]
            actual = {Path(p):h for p,h in trace["reads"]}
            assert set(actual) <= {*required, entry, core, probe}, list(actual)
            for path in required:
                assert actual.get(path) == inventory.get(path, digest(path)), (path, actual)
            text = result.stdout.decode("utf8")
            report["table" if table else "plain"] = dict(
                result=json.loads(text) if table else text, path=trace["path"], proxyKeys=trace["proxyKeys"],
                reads={p.name:h for p,h in actual.items()})
            return json.loads(text) if table else text

    plain, table = run(False), run(True)
    (out/"offline-ocr.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf8")
    assert "".join(plain.split()) == "120350814720560948", repr(plain)
    assert table == [["120","350","814"],["720","560","948"]], table
    assert all(digest(p) == inventory[p] for p in packaged)
    print("PASS local Node, JS, WASM, chi_sim + eng, text and six cells, two clean temporary profiles")


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Assertions required")
    main(*(Path(p).resolve(strict=True) for p in sys.argv[1:]))
