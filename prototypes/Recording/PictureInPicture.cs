internal static class PictureInPicture
{
    // Match the Windows corner order: lower right, lower left, upper right, upper left.
    internal static string Compose(int input, int width, int height, int corner, string timeline, string pad)
    {
        string x = corner is 1 or 3 ? "0" : "W-w";
        string y = corner < 2 ? "H-h" : "0";
        // ScreenRecorder.VideoOutput in 1.0.1 permits every valid crop.
        // Zero means "use source size" in FFmpeg, not a tiny overlay.
        int maxWidth = Math.Max(2,width / 8 * 2), maxHeight = Math.Max(2,height / 8 * 2);
        string even = maxWidth == 2 || maxHeight == 2 ? "" : ":force_divisible_by=2";
        // CameraInput emits transparent frames on disconnect. On encoder shutdown,
        // cover any queued desktop frames with the final (possibly transparent) frame.
        string end = OperatingSystem.IsWindows() ? "eof_action=repeat:repeatlast=1" : "eof_action=pass:repeatlast=0";
        return $"[{input}:v]setpts=PTS-STARTPTS,scale={maxWidth}:{maxHeight}:" +
               $"force_original_aspect_ratio=decrease{even},setsar=1[pip];" +
               $"[0:v]{timeline}[desktop];[desktop][pip]overlay={x}:{y}:" +
               $"{end},{pad}[composite]";
    }
}
