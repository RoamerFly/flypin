"""Check the original Windows serializer against the current shared history model."""

import os
import subprocess
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
HARNESS = r"""
static class Portable
{
    public static string Data = Directory.GetCurrentDirectory();
    public static int Main(string[] args)
    {
        var h = ImageSaveHistory.Load();
        const string first = @"env\data\原 位置";
        const string second = "env/data/新 位置";
        switch (args.Single())
        {
            case "seed":
                h.Favorites.Add(first);
                h.Remember(first, ".jpg");
                break;
            case "upgrade":
                if (h.LastFolder != first || h.LastFormat != ".jpg" ||
                    h.Favorites.Single() != first || h.Recent.Single() != first) return 1;
                h.Favorites.Add(second);
                h.Remember(second, ".png");
                break;
            case "downgrade":
                if (h.LastFolder != second || h.LastFormat != ".png" ||
                    !h.Favorites.SequenceEqual(new[] { first, second }) ||
                    !h.Recent.SequenceEqual(new[] { second, first })) return 2;
                h.Remember(first, ".jpg");
                break;
            case "reopen":
                if (h.LastFolder != first || h.LastFormat != ".jpg" ||
                    !h.Favorites.SequenceEqual(new[] { first, second }) ||
                    !h.Recent.SequenceEqual(new[] { first, second })) return 3;
                break;
            default: return 4;
        }
        return 0;
    }
}
"""


def check():
    original = subprocess.check_output(
        ["git", "show", "5aa87bb:ImageSaveWindow.cs"], cwd=ROOT
    ).decode("utf-8-sig")
    start = original.index("public class ImageSaveHistory")
    end = original.index("internal sealed class ImageSaveWindow", start)
    legacy = (
        "using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Xml.Serialization;\n"
        + original[start:end]
    )
    current = (ROOT / "ImageSaveHistory.cs").read_text(encoding="utf-8-sig")
    compiler = (
        Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    )
    with tempfile.TemporaryDirectory(prefix="FlyPin 历史 ") as folder:
        root = Path(folder)
        for name, source in (("legacy", legacy), ("current", current)):
            file = root / (name + ".cs")
            file.write_text(source + "\n" + HARNESS, encoding="utf-8-sig")
            subprocess.run(
                [compiler, "/nologo", file.name], cwd=root, check=True, timeout=30
            )
        for client, step in (
            ("legacy", "seed"),
            ("current", "upgrade"),
            ("legacy", "downgrade"),
            ("current", "reopen"),
        ):
            subprocess.run(
                [root / (client + ".exe"), step], cwd=root, check=True, timeout=15
            )
        if list(root.glob("*.tmp")):
            raise RuntimeError("Temporary history left behind")
        print(
            "PASS 5aa87bb -> current -> 5aa87bb -> current, recent folders, favorites and format"
        )


if __name__ == "__main__":
    check()
