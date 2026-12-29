using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // LongWindow.cs:601 supplied the scroll bar as the modal owner. Size on
    // that display before mapping, then account for the actual native frame.
    private void PositionScrollSave(Window owner)
    {
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var screen=(DesktopCapture.UsesPortal ? null : owner.Screens.ScreenFromWindow(owner)) ??
            owner.Screens.Primary ?? owner.Screens.All.FirstOrDefault();
        if (screen==null) return;
        var area=screen.WorkingArea.Intersect(screen.Bounds);
        if (area.Width<=0 || area.Height<=0) area=screen.Bounds;
        if (area.Width<=0 || area.Height<=0) return;
        double scale=OperatingSystem.IsMacOS() ? 1 : screen.Scaling;
        FitImageSave(new Size(area.Width/scale,area.Height/scale));
        // Wayland places transient surfaces. Never push a global position there.
        if (DesktopCapture.UsesPortal) return;
        void Align(int attempt)
        {
            if (!IsVisible || !owner.IsVisible || WindowState!=WindowState.Normal) return;
            var frame=FrameSize ?? ClientSize;
            // X11 can map the client before the WM reports its frame extents.
            // Wait only for that initial decoration, with a bounded fallback for
            // tiling managers that intentionally leave the window undecorated.
            if (OperatingSystem.IsLinux() && attempt<12 &&
                frame.Width<=ClientSize.Width && frame.Height<=ClientSize.Height)
            {
                DispatcherTimer.RunOnce(()=>Align(attempt+1),TimeSpan.FromMilliseconds(16));
                return;
            }
            double borderX=Math.Max(0,frame.Width-ClientSize.Width);
            double borderY=Math.Max(0,frame.Height-ClientSize.Height);
            double maxWidth=Math.Max(1,Math.Floor(area.Width/scale-borderX));
            double maxHeight=Math.Max(1,Math.Floor(area.Height/scale-borderY));
            if (Width>maxWidth) { MinWidth=Math.Min(MinWidth,maxWidth); Width=maxWidth; }
            if (Height>maxHeight) { MinHeight=Math.Min(MinHeight,maxHeight); Height=maxHeight; }
            var parent=owner.FrameSize ?? owner.ClientSize;
            int Axis(int start,int length,int origin,double parentSize,double childSize)
            {
                int span=(int)Math.Ceiling(childSize*scale);
                int centered=origin+(int)Math.Round((parentSize*scale-span)/2);
                return Math.Clamp(centered,start,start+Math.Max(0,length-span));
            }
            Position=new PixelPoint(Axis(area.X,area.Width,owner.Position.X,parent.Width,Width+borderX),
                Axis(area.Y,area.Height,owner.Position.Y,parent.Height,Height+borderY));
        }
        Opened+=(_,_)=>Dispatcher.UIThread.Post(()=>Align(0),DispatcherPriority.Loaded);
    }

    internal async Task<bool> EditScrollCopy(Window owner, SKBitmap pixels, bool horizontal,
        CancellationToken cancel, ArchiveTicket? archive)
    {
        if (cancel.IsCancellationRequested || closed || !owner.IsVisible) return false;
        if (pinEditor != null) { pinEditor.Activate(); return false; }
        if (preparingPin || savingImage) throw new IOException("请先完成当前保存操作。");

        preparingPin = true;
        SKBitmap? copy = null;
        SaveWindow? child = null;
        try
        {
            // The caller keeps the immutable stitch alive until this task returns.
            // Do not let a cancellation race the native copy or allow edits to share it.
            copy = await Task.Run(() => pixels.Copy(), cancel)
                ?? throw new IOException("无法复制长截图，请释放一些内存后重试。");
            if (cancel.IsCancellationRequested || closed || !owner.IsVisible) return false;

            var editor = new SaveWindow
            {
                pinExport = true, Topmost = owner.Topmost
            };
            pinEditor = child = editor;
            editor.SourceActions.IsVisible = editor.DesktopActions.IsVisible = false;
            editor.CopyCommand.IsVisible = editor.WindowSharing.IsVisible = false;
            editor.GlobalF1.IsVisible = editor.PauseFullscreen.IsVisible = false;
            editor.CancelExport.IsVisible = true;
            editor.Save.ContextMenu = null;
            ToolTip.SetTip(editor.Save, $"{DesktopKeys.Label}+S 保存，Esc 取消");
            editor.SetSource(copy, horizontal);
            copy = null; // Owned by editor, including after crop or rotation.
            editor.ConfigureImageSave();
            // ImageSaveWindow.Save(bar, image, directory, "长截图") in 1.0.1.
            // Keep the common dialog title, using the supplied name as its filename.
            editor.Stem.Text = "长截图";
            editor.PositionScrollSave(owner);
            editor.currentArchive = archive;

            void CancelEditor()
            {
                if (editor.closed || !cancel.IsCancellationRequested) return;
                editor.folderPicker?.Cancel();
                foreach (var dialog in editor.OwnedWindows.ToArray()) dialog.Close();
                // An explicit save already writing to disk must finish atomically.
                if (!editor.savingImage && !editor.closed) editor.Close();
            }
            editor.Deactivated += (_, _) =>
            {
                // A conflict dialog may open after cancellation during a folder check.
                if (cancel.IsCancellationRequested) Dispatcher.UIThread.Post(CancelEditor);
            };
            editor.Save.PropertyChanged += (_, change) =>
            {
                // SaveImageAsync resets the caption on both success and failure.
                if (cancel.IsCancellationRequested && change.Property == ContentControl.ContentProperty)
                    Dispatcher.UIThread.Post(CancelEditor);
            };
            using var registration = cancel.Register(() => Dispatcher.UIThread.Post(CancelEditor));
            if (cancel.IsCancellationRequested || !owner.IsVisible) return false;
            await ShowSaveDialog(editor, owner, cancel);
            if (!closed)
            {
                // Favorites can be changed independently of saving. Only adopt a
                // destination and format if the actual export was committed.
                history = editor.history;
                if (editor.exportedPath is string path)
                {
                    placeVersion++;
                    ClearMissingPlace();
                    Folder.Text = Path.GetDirectoryName(path);
                    int index = Array.IndexOf(Extensions, NormalizeExtension(Path.GetExtension(path)));
                    if (index >= 0) Format.SelectedIndex = index;
                    ForgetRelink();
                    Report("已保存   " + Path.GetFileName(path));
                }
                RefreshPlaces();
            }
            return editor.exportedPath != null;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return false; }
        finally
        {
            if (!ReferenceEquals(copy, child?.source)) copy?.Dispose();
            if (ReferenceEquals(pinEditor, child)) pinEditor = null;
            preparingPin = false;
            if (child is { closed: false }) child.Close();
        }
    }
}
