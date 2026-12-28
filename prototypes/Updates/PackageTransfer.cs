using System.Security.Cryptography;

namespace FlyPin.Updates;

// A verified download is still an archive. Extraction, platform signing and
// switching the installation require separate checks by the installation host.
public sealed partial class PackageTransfer : IDisposable
{
    private readonly FileStream file;
    public async Task CopyToAsync(Stream destination, CancellationToken cancel)
    {
        file.Position = 0;
        await file.CopyToAsync(destination, cancel);
    }
    private readonly PackageCatalog.Selection selection;
    internal bool IsDesktop => selection.IsDesktop;
    private PackageTransfer(FileStream file, PackageCatalog.Selection selection) =>
        (this.file, this.selection) = (file, selection);
    public void Dispose() => file.Dispose();

    public static Task VerifyAsync(PackageCatalog.Selection item, Stream source, CancellationToken cancel) =>
        CopyVerified(item, source, Stream.Null, null, cancel);

    public static async Task<PackageTransfer> StageAsync(PackageCatalog.Selection item, Stream source,
        string stagingDirectory, IProgress<long>? progress, CancellationToken cancel)
    {
        if (item.Action != UpdateAction.Stage)
            throw new InvalidOperationException("此安装方式或版本不能自动暂存更新。");
        cancel.ThrowIfCancellationRequested();
        var path = Path.Combine(stagingDirectory, Path.GetRandomFileName());
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan
        };
        if (OperatingSystem.IsWindows()) options.Options |= FileOptions.DeleteOnClose;
        else options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var file = new FileStream(path, options);
        try
        {
            // Unlink immediately on Unix so a killed process cannot strand a partial package.
            if (!OperatingSystem.IsWindows()) File.Delete(path);
            await CopyVerified(item, source, file, progress, cancel);
            await file.FlushAsync(cancel);
            file.Position = 0;
            cancel.ThrowIfCancellationRequested();
            return new PackageTransfer(file, item);
        }
        catch { await file.DisposeAsync(); throw; }
    }

    internal static async Task CopyVerified(PackageCatalog.Selection item, Stream source, Stream output,
        IProgress<long>? progress, CancellationToken cancel)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[131072];
        long total = 0;
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            int limit = (int)Math.Min(buffer.Length, item.Length - total + 1);
            int n = await source.ReadAsync(buffer.AsMemory(0, limit), cancel);
            if (n == 0) break;
            total += n;
            if (total > item.Length) throw new InvalidDataException("更新文件过长。");
            hash.AppendData(buffer, 0, n);
            await output.WriteAsync(buffer.AsMemory(0, n), cancel);
            progress?.Report(total);
        }
        cancel.ThrowIfCancellationRequested();
        if (total != item.Length || !hash.GetHashAndReset().AsSpan().SequenceEqual(Convert.FromHexString(item.Digest)))
            throw new InvalidDataException("更新文件长度或摘要不符。");
    }
}
