using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// Fixture processes use the production verifier and installer without competing with the desktop instance.
internal static class UpdateSmoke
{
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args.Length > 0 && args[0] == "--apply-update")
                return UpdateInstaller.Apply(args);
            Portable.Prepare();
            if (args.Length == 2 && args[0] == "--check")
                Check(args[1]).GetAwaiter().GetResult();
            else if (args.Length == 3 && args[0] == "--match-runtime")
            {
                var catalog = UpdateInfo.Read(File.ReadAllBytes(Path.Combine(args[1], "latest.json")));
                Require(catalog.CheckRuntime(args[2]), "packaged runtime must match signed catalog");
                Console.WriteLine("PASS signed seven-file runtime matches actual portable contents");
            }
            else if (args.Length == 2 && args[0] == "--require-package")
            {
                var handler = new UpdateHandler(args[1]);
                var client = new UpdateClient(handler);
                var catalog = client.Check(CancellationToken.None).GetAwaiter().GetResult();
                Require(catalog.Version > FlyPinInfo.Version && catalog.MinimumVersion > FlyPinInfo.Version && catalog.RequiresPackage,
                        "EXE-only updates cannot supply a changed runtime");
                ExpectInvalidAsync(() => client.Download(catalog, null, CancellationToken.None)).GetAwaiter().GetResult();
                Require(!handler.RequestedProgram && Directory.GetFileSystemEntries(Portable.Temp).Length == 0,
                        "no EXE download or staging for legacy installation");
            }
            else if (args.Length == 2 && args[0] == "--runtime-mismatch")
            {
                var handler = new UpdateHandler(args[1]);
                var client = new UpdateClient(handler);
                var catalog = client.Check(CancellationToken.None).GetAwaiter().GetResult();
                Require(!catalog.RequiresPackage, "intact runtime should be eligible");
                string ocr = Path.Combine(Portable.Root, "ocr", "ocr.cjs");
                string manifest = Path.Combine(Portable.Bin, "components.sha256");
                File.WriteAllText(ocr, "previous OCR");
                ExpectInvalidAsync(() => client.Download(catalog, null, CancellationToken.None)).GetAwaiter().GetResult();
                // A coherent older package can have a valid but different local manifest.
                var lines = File.ReadAllLines(manifest);
                using (var hash = System.Security.Cryptography.SHA256.Create())
                    lines[2] = BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(ocr))).Replace("-", "") + " env/ocr/ocr.cjs";
                File.WriteAllLines(manifest, lines);
                Require(ComponentRepair.Inspect().Count == 0, "expected valid older package");
                catalog = client.Check(CancellationToken.None).GetAwaiter().GetResult();
                Require(catalog.RequiresPackage, "different signed component set");
                ExpectInvalidAsync(() => client.Download(catalog, null, CancellationToken.None)).GetAwaiter().GetResult();
                File.Delete(manifest);
                Require(client.Check(CancellationToken.None).GetAwaiter().GetResult().RequiresPackage, "missing manifest");
                Require(!handler.RequestedProgram && Directory.GetFileSystemEntries(Portable.Temp).Length == 0,
                    "EXE requested or staged before runtime check");
                Console.WriteLine("PASS changed, mismatched and missing components require complete package");
            }
            else if (args.Length == 2 && args[0] == "--handoff")
            {
                using (var helper = UpdateInstaller.Start(StagedUpdate.At(Portable.Temp, args[1])))
                {
                    File.WriteAllText(Path.Combine(Portable.Data, "helper-pid.txt"), helper.Id.ToString());
                    for (int attempt = 0; attempt < 100; attempt++)
                    {
                        if (File.Exists(Path.Combine(Portable.Data, "exit-old"))) return 0;
                        if (helper.HasExited) return 8;
                        Thread.Sleep(100);
                    }
                    return 9;
                }
            }
            else if (args.Length == 2 && args[0] == "--update-ready")
            {
                if (File.Exists(Path.Combine(Portable.Data, "reject-new")))
                    return 7;
                File.WriteAllText(Path.Combine(Portable.Data, "started.txt"), FlyPinInfo.Version.ToString());
                UpdateInstaller.ConfirmReady(args[1]);
                Thread.Sleep(1500);
            }
            else
                File.WriteAllText(Path.Combine(Portable.Data, "restored.txt"), FlyPinInfo.Version.ToString());
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    static async Task Check(string assets)
    {
        var handler = new UpdateHandler(assets);
        var client = new UpdateClient(handler);
        var catalog = await client.Check(CancellationToken.None);
        Require(catalog.Version > FlyPinInfo.Version && catalog.Notes.Contains("更新"), "signed version and notes");
        var progress = new ProgressCapture();
        var staged = await client.Download(catalog, progress, CancellationToken.None);
        Require(progress.Value == 100 && File.Exists(staged.Catalog), "verified download and progress");
        staged.Cleanup();
        await CheckResume(catalog, handler);
        var envelope = new JavaScriptSerializer().Deserialize<UpdateInfo.Envelope>(handler.Catalog);
        var contents = Convert.FromBase64String(envelope.payload);
        contents[contents.Length / 2] ^= 1;
        envelope.payload = Convert.ToBase64String(contents);
        ExpectInvalid(() => UpdateInfo.Read(System.Text.Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(envelope))));
        handler.Tamper = true;
        await ExpectInvalidAsync(() => client.Download(catalog, null, CancellationToken.None));
        handler.Truncate = true;
        await ExpectInvalidAsync(() => client.Download(catalog, null, CancellationToken.None));
        handler.Block = true;
        using (var cancel = new CancellationTokenSource(150))
        {
            try { await client.Download(catalog, null, cancel.Token); throw new Exception("Download ignored cancellation."); }
            catch (OperationCanceledException) { }
        }
        Require(Directory.GetDirectories(Portable.Temp, "update-*").Length == 0, "failed and canceled downloads clean up");
        handler.BadRedirect = true;
        await ExpectInvalidAsync(() => client.Check(CancellationToken.None));
        handler.BadRedirect = false;
        handler.NotFound = true;
        Require(await client.Check(CancellationToken.None) == null, "older releases can have no catalog");
        Console.WriteLine("PASS: signed catalog, pinned redirect, progress, edited catalog and binary, short file, cancellation, cleanup and missing catalog");
    }

    static async Task CheckResume(UpdateInfo catalog, UpdateHandler handler)
    {
        string cache = Path.Combine(Portable.Temp, "resume-" + catalog.Digest + ".part");
        foreach (string mode in new[] { "resume", "ignore", "unsatisfiable", "invalid", "damaged" })
        {
            handler.Mode = "disconnect";
            try
            {
                await new UpdateClient(handler).Download(catalog, null, CancellationToken.None);
                throw new Exception("Interrupted response was accepted.");
            }
            catch (EndOfStreamException) { }
            Require(new FileInfo(cache).Length == 1234, "interrupted prefix retained");
            if (mode == "damaged")
                File.WriteAllBytes(cache, new byte[1234]);
            handler.Mode = mode;
            var retry = new UpdateClient(handler);
            var progress = new ProgressCapture();
            if (mode == "invalid" || mode == "damaged")
            {
                await ExpectInvalidAsync(() => retry.Download(catalog, progress, CancellationToken.None));
                Require(progress.Value < 100, "unverified program never completes");
            }
            else
            {
                var stage = await retry.Download(catalog, progress, CancellationToken.None);
                catalog.VerifyProgram(stage.Incoming);
                Require(progress.Value == 100, "verified retry");
                stage.Cleanup();
            }
            Require(!File.Exists(cache), "finished retry removes partial file");
        }
        handler.Mode = null;
        Console.WriteLine("PASS: interrupted download, redirected Range, 200 and 416 fallback, invalid range and damaged prefix");
    }

    static void Require(bool ok, string what)
    {
        if (!ok) throw new Exception("Failed: " + what);
    }

    static void ExpectInvalid(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("An invalid update was accepted.");
    }

    static async Task ExpectInvalidAsync(Func<Task> action)
    {
        try { await action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("An invalid update was accepted.");
    }

    sealed class ProgressCapture : IProgress<int>
    {
        internal int Value;
        public void Report(int value)
        {
            Require(value >= Value && value <= 100, "monotonic progress");
            Value = value;
        }
    }

    sealed class UpdateHandler : HttpMessageHandler
    {
        internal string Mode;
        internal readonly string Catalog;
        readonly byte[] exe;
        internal bool RequestedProgram, Tamper, Truncate, Block, BadRedirect, NotFound;
        internal UpdateHandler(string folder)
        {
            Catalog = File.ReadAllText(Path.Combine(folder, "latest.json"));
            exe = File.ReadAllBytes(Directory.GetFiles(folder, "*-update.exe")[0]);
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            if (request.RequestUri.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                RequestedProgram = true;
            bool resume = Mode != null && Mode != "disconnect";
            Require(resume ? request.Headers.Range != null && request.Headers.Range.ToString() == "bytes=1234-"
                           : request.Headers.Range == null, "range at every redirect");
            if (NotFound) return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (request.RequestUri.Host == "github.com")
            {
                var reply = new HttpResponseMessage(HttpStatusCode.Redirect);
                reply.Headers.Location = new Uri((BadRedirect ? "https://example.com" : "https://release-assets.githubusercontent.com") +
                                                  request.RequestUri.AbsolutePath);
                return reply;
            }
            if (request.RequestUri.AbsolutePath.EndsWith("/latest.json", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Catalog) };
            Require(request.RequestUri.AbsolutePath == "/RoamerFly/flypin/releases/download/v0.36.1/FlyPin-0.36.1-Windows-x64-update.exe",
                    "version-specific asset request");
            if (Block) await Task.Delay(Timeout.Infinite, cancel);
            var bytes = (byte[])exe.Clone();
            if (Mode == "disconnect")
            {
                var shortBody = new ByteArrayContent(bytes, 0, 1234);
                shortBody.Headers.ContentLength = bytes.Length;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = shortBody };
            }
            if (Mode == "unsatisfiable")
            {
                Mode = null;
                return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
            }
            if (resume && Mode != "ignore")
            {
                var tail = new ByteArrayContent(bytes, 1234, bytes.Length - 1234);
                tail.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(
                    Mode == "invalid" ? 1233 : 1234, bytes.Length - 1, bytes.Length);
                return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = tail };
            }
            if (Tamper) bytes[bytes.Length / 2] ^= 1;
            if (Truncate) Array.Resize(ref bytes, bytes.Length - 1);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }
    }
}

internal static class JadeDialog
{
    internal static void Show(string text, string title)
    {
        var stage = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        string data = Path.Combine(stage.Parent.Parent.FullName, "data");
        File.WriteAllText(Path.Combine(data, "update-error.txt"), title + "\n" + text);
    }
}
