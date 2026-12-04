// This worker reads only local files. Its engine, WASM and language data live beside it.
const fs = require("node:fs");
const path = require("node:path");
const load = require("./tesseract-core-lstm.js");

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
            for (const row of rows) {
                const cells = row.map(cell => {
                    if (cell === null) return "";
                    const [x,y,w,h] = cell;
                    api.SetPageSegMode(7);
                    api.SetRectangle(x,y,w,h);
                    return api.GetUTF8Text().replace(/\s+/g," ").trim();
                });
                process.stdout.write(cells.join("\t")+"\n");
            }
        } else {
            api.SetPageSegMode(6);
            process.stdout.write(api.GetUTF8Text());
        }
    } finally { api.End(); engine.destroy(api); }
}
main().catch(e => { console.error(e.message); process.exitCode = 1; });
