using FlyPin.Core;

internal static class PrintChecks
{
    internal static void Run()
    {
        foreach (var paper in Enum.GetValues<PrintPaper>())
        foreach (bool landscape in new[] { false, true })
        foreach (bool horizontal in new[] { false, true })
        foreach (bool paginate in new[] { false, true })
        {
            var (w, h) = horizontal ? (5131, 530) : (530, 5131);
            var layout = new PrintLayout(w, h, paper, landscape, paginate);
            if (landscape != (layout.Width > layout.Height) || paginate != (layout.Pages.Count > 1))
                throw new InvalidDataException("Paper orientation or page count");
            int end = 0;
            foreach (var p in layout.Pages)
            {
                var r = p.Source;
                if ((horizontal ? r.X : r.Y) != end || (horizontal ? r.Height != h : r.Width != w) ||
                    Math.Abs(p.Width / r.Width - p.Height / r.Height) > 1e-8 ||
                    p.X < 35.999 || p.Y < 35.999 || p.X + p.Width > layout.Width - 35.999 ||
                    p.Y + p.Height > layout.Height - 35.999)
                    throw new InvalidDataException("Print placement or source gap");
                end = horizontal ? r.Right : r.Bottom;
            }
            if (end != (horizontal ? w : h)) throw new InvalidDataException("Missing last image strip");
        }
        try { _ = new PrintLayout(1, 32768, PrintPaper.A4, false, true); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("Unreasonable page count accepted");
    }
}
