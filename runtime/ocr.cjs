// This worker reads only local files. Its engine, WASM and language data live beside it.
const fs = require("node:fs");
const path = require("node:path");
const load = require("./tesseract-core-lstm.js");

// Only the long-image client needs coordinates. Keep normal text and table outputs unchanged.
function positioned(api, engine, mode, text) {
    if (!text.trim()) return [];
    const level = mode === "rows" ? 2 : 3; // Tesseract RIL_TEXTLINE or RIL_WORD
    const iterator = api.GetIterator();
    const boxes = [];
    try {
        do {
            const value = iterator.GetUTF8Text(level).trim();
            if (!value) continue;
            const {x0, y0, x1, y1} = iterator.getBoundingBox(level);
            boxes.push({x0, y0, x1, y1, text:value});
        } while (iterator.Next(level));
    } finally { engine.destroy(iterator); }
    return boxes;
}

// A block pass can split one large line into several overlapping "rows".
// Retry only when the boxes share a vertical band and progress horizontally.
function splitLine(rows) {
    if (rows.length < 2 || rows.length > 12) return false;
    const common = Math.min(...rows.map(r => r.y1)) - Math.max(...rows.map(r => r.y0));
    const tallest = Math.max(...rows.map(r => r.y1 - r.y0));
    return tallest > 0 && common >= tallest * 0.65 &&
        rows.every((r, i) => !i || (r.x0 > rows[i-1].x0 && r.x1 > rows[i-1].x1));
}

async function main() {
    const engine = await load();
    engine.FS.mkdir("/models");
    for (const language of ["chi_sim", "eng"]) {
        const name = language + ".traineddata";
        engine.FS.writeFile("/models/" + name, fs.readFileSync(path.join(__dirname, "models", name)));
    }
    engine.FS.writeFile("/input", fs.readFileSync(process.argv[2]));
    const api = new engine.TessBaseAPI();
    try {
        if (api.Init("/models", "chi_sim+eng", 1) !== 0 || api.SetImageFile(1, 0) !== 0)
            throw new Error("Could not load local OCR models or image.");
        if (process.argv[3]) {
            const rows = JSON.parse(fs.readFileSync(process.argv[3], "utf8"));
            const result = rows.map(row => row.map(cell => {
                if (cell === null) return "";
                const [x, y, w, h] = cell;
                api.SetPageSegMode(6);
                api.SetRectangle(x, y, w, h);
                return api.GetUTF8Text().split(/\r?\n/).map(line => line.replace(/[^\S\r\n]+/g, " ").trim())
                    .filter(Boolean).join("\n");
            }));
            process.stdout.write(JSON.stringify(result));
        } else {
            api.SetPageSegMode(6);
            let text = api.GetUTF8Text();
            const mode = process.argv[5];
            const confidence = api.MeanTextConf();
            let boxes = mode && positioned(api, engine, mode, text);
            let nativeSize = false;
            if (process.argv[4] && confidence < 75) {
                const fragmented = text.trim().includes("\n") &&
                    splitLine(positioned(api, engine, "rows", text));
                engine.FS.writeFile("/input", fs.readFileSync(process.argv[4]));
                if (api.SetImageFile(1, 0) === 0) {
                    api.SetPageSegMode(6);
                    const native = api.GetUTF8Text();
                    const nativeConfidence = api.MeanTextConf();
                    if (native.trim() && nativeConfidence >= confidence + 10) {
                        text = native;
                        nativeSize = true;
                        if (mode) boxes = positioned(api, engine, mode, text);
                    } else if (fragmented && splitLine(positioned(api, engine, "rows", native)) &&
                               api.SetImageFile(1, 0) === 0) {
                        api.SetPageSegMode(7);
                        const line = api.GetUTF8Text();
                        if (line.trim() && api.MeanTextConf() >= Math.max(70, confidence, nativeConfidence + 10)) {
                            text = line;
                            nativeSize = true;
                            if (mode) boxes = positioned(api, engine, mode, text);
                        }
                    }
                }
            }
            process.stdout.write(mode ? JSON.stringify({nativeSize, boxes}) : text);
        }
    } finally { api.End(); engine.destroy(api); }
}
main().catch(e => { console.error(e.message); process.exitCode = 1; });
