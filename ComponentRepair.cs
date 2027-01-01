using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

internal static class ComponentRepair
{
    // Paths come only from this list, never from the archive or the local checksums.
    static readonly string[] Files = {
        "env/bin/ffmpeg.exe", "env/bin/node.exe", "env/ocr/ocr.cjs",
        "env/ocr/tesseract-core-lstm.js", "env/ocr/tesseract-core-lstm.wasm",
        "env/ocr/models/chi_sim.traineddata", "env/ocr/models/eng.traineddata"
    };

    static string Local(string name, string root = null)
    {
        string path = root ?? AppDomain.CurrentDomain.BaseDirectory;
        foreach (string part in name.Split('/'))
        {
            path = Path.Combine(path, part);
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("组件路径包含链接，已停止修复。" + name);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return path;
    }

    static string Hash(string path)
    {
        using (var sha = SHA256.Create())
        using (var input = File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
    }

    internal static Dictionary<string, string> Inspect()
    {
        return InspectAt(AppDomain.CurrentDomain.BaseDirectory, null);
    }

    internal static bool MatchesRuntime(string root, string[] required)
    {
        if (required == null || required.Length != Files.Length) return false;
        try { return InspectAt(root, required).Count == 0; }
        catch (InvalidDataException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    static Dictionary<string, string> InspectAt(string root, string[] required)
    {
        var damaged = new Dictionary<string, string>();
        var manifest = new FileInfo(Local("env/bin/components.sha256", root));
        const string error = "组件校验清单缺失或损坏，请使用完整安装包或重新解压原版便携包。";
        if (!manifest.Exists || manifest.Length > 4096) throw new InvalidDataException(error);
        var lines = File.ReadAllLines(manifest.FullName);
        if (lines.Length != Files.Length) throw new InvalidDataException(error);
        for (int i = 0; i < Files.Length; i++)
        {
            string name = Files[i], line = lines[i];
            if (line.Length < 65 || line.Substring(64) != " " + name ||
                !System.Text.RegularExpressions.Regex.IsMatch(line.Substring(0, 64), @"\A[0-9A-F]{64}\z"))
                throw new InvalidDataException(error);
            string expected = line.Substring(0, 64);
            if (required != null && required[i] != expected)
                throw new InvalidDataException("此版本需要完整运行组件。");
            string path = Local(name, root);
            if (!File.Exists(path) || Hash(path) != expected) damaged.Add(name, expected);
        }
        return damaged;
    }

    internal static void Restore(string zip)
    {
        var damaged = Inspect();
        var staged = new Dictionary<string, string>();
        try
        {
            using (var file = File.OpenRead(zip))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Read))
            {
                foreach (var pair in damaged)
                {
                    var entry = archive.GetEntry(pair.Key);
                    const int limit = 512 * 1024 * 1024;
                    if (entry == null || entry.Length <= 0 || entry.Length > limit)
                        throw new InvalidDataException("便携包缺少有效组件 " + pair.Key);
                    string directory = Path.GetDirectoryName(Local(pair.Key));
                    Directory.CreateDirectory(directory);
                    string temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".part");
                    using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        staged.Add(pair.Key, temp);
                        using (var input = entry.Open())
                        {
                            var buffer = new byte[65536];
                            int count;
                            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                if (output.Length + count > entry.Length)
                                    throw new InvalidDataException("组件长度异常 " + pair.Key);
                                output.Write(buffer, 0, count);
                            }
                        }
                    }
                    if (Hash(temp) != pair.Value)
                        throw new InvalidDataException("组件校验失败，请选择与安装时一致的便携包。" + pair.Key);
                }
            }
            // Validate the entire selection first. Each replacement is atomic and can be retried.
            foreach (var pair in staged)
            {
                string path = Local(pair.Key);
                if (File.Exists(path)) File.Replace(pair.Value, path, null);
                else File.Move(pair.Value, path);
            }
            if (Inspect().Count != 0) throw new IOException("部分组件仍异常，请重新检查。");
        }
        finally
        {
            foreach (string path in staged.Values)
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        }
    }
}
