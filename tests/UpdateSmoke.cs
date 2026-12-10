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
        internal readonly string Catalog;
        readonly byte[] exe;
        internal bool Tamper, Truncate, Block, BadRedirect, NotFound;
        internal UpdateHandler(string folder)
        {
            Catalog = File.ReadAllText(Path.Combine(folder, "latest.json"));
            exe = File.ReadAllBytes(Directory.GetFiles(folder, "*-update.exe")[0]);
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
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
