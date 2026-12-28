using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private ArchiveTicket? currentArchive;
    private readonly SemaphoreSlim archiveWriter = new(1, 1);
    private int pendingArchives;
    private bool closeAfterArchives;

    private ArchiveTicket? NewArchiveTicket()
    {
        try { return CaptureArchiveOptions.Read().Enabled ? new ArchiveTicket(this) : null; }
        catch (Exception error) { Report("无法读取自动留存设置。" + error.Message); return null; }
    }

    internal sealed class ArchiveTicket(SaveWindow owner)
    {
        // One ticket follows a captured image through the editor, pins and OCR.
        // Only the first matching action owns the write. Release on write failure
        // so a later explicit action can retry without duplicating an output.
        private bool claimed;
        internal bool Wants(ArchiveTrigger trigger)
        {
            if (claimed || owner.closed) return false;
            try
            {
                var options = CaptureArchiveOptions.Read();
                return options.Enabled && (options.Triggers & trigger) != 0;
            }
            catch (Exception e) { owner.Report("无法读取自动留存设置。" + e.Message); return false; }
        }

        internal void SavePng(ArchiveTrigger trigger, byte[] png) =>
            SaveView(trigger, () => SKBitmap.Decode(png) ?? throw new IOException("贴图无法解码。"));

        internal void SaveView(ArchiveTrigger trigger, Func<SKBitmap> snapshot)
        {
            if (!Wants(trigger)) return;
            try
            {
                using var pixels = snapshot();
                Save(trigger, pixels);
            }
            catch (Exception e) { owner.Report("无法生成自动留存图像。" + e.Message); }
        }

        internal void Save(ArchiveTrigger trigger, SKBitmap pixels) => _ = Write(trigger, pixels);

        private async Task Write(ArchiveTrigger trigger, SKBitmap pixels)
        {
            if (claimed || owner.closed) return;
            bool counted = false;
            try
            {
                var options = CaptureArchiveOptions.Read();
                if (!options.Enabled || (options.Triggers & trigger) == 0) return;
                var now = DateTime.Now;
                var output = options.Output();
                // Caller may close an OCR or pin window as soon as this method yields.
                using var hold = new SKBitmap();
                if (!pixels.ExtractSubset(hold, new SKRectI(0, 0, pixels.Width, pixels.Height)))
                    throw new IOException("无法读取截图。");
                claimed = counted = true;
                owner.pendingArchives++;
                await owner.archiveWriter.WaitAsync();
                string path;
                try
                {
                    path = await Task.Run(() => owner.ExportQuick(hold,
                        new(hold.Width, hold.Height, 0, "", 92, false, true), output, now));
                }
                finally { owner.archiveWriter.Release(); }
                if (options.KeepDays > 0)
                {
                    try { await Task.Run(() => CaptureArchiveRetention.Record(Portable.Data, path, options.KeepDays)); }
                    catch (Exception error)
                    {
                        if (!owner.closed) owner.Report("留存成功，清理未完成。" + error.Message);
                    }
                }
            }
            catch (Exception error)
            {
                claimed = false;
                if (!owner.closed) owner.Report("截图留存失败。" + error.Message);
            }
            finally
            {
                if (counted) owner.FinishArchive();
            }
        }
    }

    private void FinishArchive()
    {
        if (--pendingArchives != 0 || !closeAfterArchives || closed) return;
        closeAfterArchives = false;
        Close();
    }

    private void ArchiveCurrent(ArchiveTrigger trigger)
    {
        if (currentArchive?.Wants(trigger) != true) return;
        try
        {
            using var view = CurrentPixels();
            if (view != null) currentArchive.Save(trigger, view);
        }
        catch (Exception error) { Report("无法生成留存图像。" + error.Message); }
    }
}
