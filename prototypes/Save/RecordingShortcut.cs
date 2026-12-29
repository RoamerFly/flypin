using Avalonia.Controls;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static readonly ShortcutBinding RecordingF8 = new("F8",0);
    private RecordingPause? recordingPause;
#if CLASSIC_NATIVE
    private Func<Window,Action,GlobalShortcut>? testRecordingPause;
#endif

    // A compact recorder must have a working way to reveal its controls
    // before hiding them. A 1.0.1 profile can already own unmodified F8.
    internal IDisposable UseRecordingPause(Window toolbar, Action pause)
    {
        if (closed || recordingPause != null)
            throw new InvalidOperationException("当前无法使用 F8 暂停录屏，请先结束正在进行的录屏。");
        if (registered.TryGetValue(RecordingF8,out var existing))
            return recordingPause = new RecordingPause(this,existing,pause,borrowed:true);

        RecordingPause? route = null;
        void Press()
        {
            // Native messages may be queued before release and delivered
            // during a later recording. Only the original route may fire.
            if (!closed && route != null && recordingPause == route) route.Press();
        }
        try
        {
#if CLASSIC_NATIVE
            var native = (testRecordingPause ?? GlobalShortcut.RegisterRecordingPause)(toolbar,Press);
#else
            var native = GlobalShortcut.RegisterRecordingPause(toolbar,Press);
#endif
            return recordingPause = route = new RecordingPause(this,native,pause,borrowed:false);
        }
        catch (InvalidOperationException error)
        {
            throw new InvalidOperationException("F8 已被占用或无法注册，未启动全屏录制。请释放快捷键或缩小选区。",error);
        }
        catch (Exception error) when (error is NotSupportedException or DllNotFoundException or
            EntryPointNotFoundException or BadImageFormatException)
        {
            throw new InvalidOperationException("此桌面无法注册 F8 暂停键，未启动全屏录制。请缩小选区，让控制条保持可见。",error);
        }
    }

    private void ReleaseOrdinaryBinding(GlobalShortcut key)
    {
        // Disabling or editing ordinary shortcuts must not strand a hidden
        // recorder. Its exclusive use ends on pause, failure or teardown.
        if (recordingPause?.Native != key) key.Dispose();
    }

    private sealed class RecordingPause(SaveWindow owner, GlobalShortcut native, Action pause, bool borrowed) : IDisposable
    {
        internal GlobalShortcut Native { get; } = native;
        internal void Press() => pause();
        public void Dispose() => Release(shutdown:false);

        internal void Release(bool shutdown)
        {
            if (owner.recordingPause != this) return;
            owner.recordingPause = null;
            if (owner.registered.GetValueOrDefault(RecordingF8) == Native)
            {
                // A borrowed registration is attached to the main window.
                // Its existing callback will now use the latest profile.
                if (borrowed && !shutdown) return;
                owner.registered.Remove(RecordingF8);
            }
            Native.Dispose();
            // A temporary registration belonged to the toolbar. If ordinary
            // F8 was enabled in the meantime, bind it to the main window.
            if (!shutdown && !owner.closed && owner.GlobalF1.IsVisible &&
                owner.GlobalF1.IsChecked == true && owner.bindings.ContainsKey(RecordingF8))
                owner.RefreshShortcut(true,out _);
        }
    }
}
