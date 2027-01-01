// 1.0.1 fits the native camera aspect ratio inside one quarter of the
// selected region. Keep a fixed transparent canvas for disconnected frames,
// with unused space on the inside, never between the image and its corner.
internal readonly record struct PictureInPicture(int Width, int Height, int Corner, bool OddRegion)
{
    internal static PictureInPicture Fit(int width,int height,int corner) =>
        new(Math.Max(2,width / 8 * 2),Math.Max(2,height / 8 * 2),corner,((width | height) & 1) != 0);

    private bool Left => Corner is 1 or 3;
    private bool Top => Corner >= 2;
    internal string Size => FormattableString.Invariant($"{Width}x{Height}");

    internal string CameraFilter()
    {
        string x = Left ? "0" : "ow-iw";
        string y = Top ? "0" : "oh-ih";
        return FormattableString.Invariant($"scale={Width}:{Height}:force_original_aspect_ratio=decrease,format=rgba,pad={Width}:{Height}:{x}:{y}:color=black@0");
    }

    internal string Compose(int input, string timeline, string pad, bool prepared)
    {
        string x = Left ? "0" : "W-w";
        string y = Top ? "0" : "H-h";
        string prepare = prepared ? "" : CameraFilter() + ",";
        // The default 4:2:0 overlay rounds right/bottom offsets down to
        // chroma boundaries. Place the image before padding and subsampling.
        string format = OddRegion ? ":format=rgb" : "";
        // CameraInput emits transparent frames on disconnect. On encoder shutdown,
        // cover any queued desktop frames with the final (possibly transparent) frame.
        string end = OperatingSystem.IsWindows() ? "eof_action=repeat:repeatlast=1" : "eof_action=pass:repeatlast=0";
        return $"[{input}:v]setpts=PTS-STARTPTS,{prepare}setsar=1[pip];" +
               $"[0:v]{timeline}[desktop];[desktop][pip]overlay={x}:{y}:" +
               $"{end}{format},{pad}[composite]";
    }
}
