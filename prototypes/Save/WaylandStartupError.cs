using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Avalonia cannot render a window if the compositor lacks a required protocol.
// GTK 3 is optional and can display the recovery steps on older compositors.
internal static class WaylandStartupError
{
    private const string Gtk = "libgtk-3.so.0";
    private const string Hint = "当前 Wayland 桌面缺少 FlyPin 所需的窗口协议。\n请升级桌面环境，或启用 Xwayland 后重新打开 FlyPin。也可以切换到 X11 会话。";

    internal static int Show(string reason)
    {
        Console.Error.WriteLine($"FlyPin: {Hint}\n{reason}");
        try
        {
            if (gtk_init_check(0, 0) != 0)
            {
                // GTK_MESSAGE_ERROR, GTK_BUTTONS_CLOSE. Only pass a constant format.
                nint dialog = gtk_message_dialog_new(0, 0, 3, 2, Hint);
                if (dialog != 0)
                {
                    try
                    {
                        gtk_window_set_title(dialog, "FlyPin 启动失败");
                        gtk_dialog_run(dialog);
                    }
                    finally { gtk_widget_destroy(dialog); }
                }
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            // The terminal still has the actionable message on systems without GTK.
        }
        return 1;
    }

    [DllImport(Gtk)] private static extern int gtk_init_check(nint argc, nint argv);
    [DllImport(Gtk)] private static extern nint gtk_message_dialog_new(nint parent, int flags, int type, int buttons, string format);
    [DllImport(Gtk)] private static extern void gtk_window_set_title(nint window, string title);
    [DllImport(Gtk)] private static extern int gtk_dialog_run(nint dialog);
    [DllImport(Gtk)] private static extern void gtk_widget_destroy(nint widget);
}
