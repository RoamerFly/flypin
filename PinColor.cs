using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

internal static class PinColor
{
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    static bool Number(string token, double max, out double value)
    {
        return Double.TryParse(token, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, Invariant,
                               out value) &&
               value >= 0 && value <= max;
    }
    static bool Channel(string token, double scale, out double value)
    {
        bool percent = token.EndsWith("%", StringComparison.Ordinal);
        double n;
        bool valid = Number(percent ? token.Substring(0, token.Length - 1) : token, percent ? 100 : scale, out n);
        value = n / (percent ? 100 : scale);
        return valid;
    }
    static int ByteValue(double value)
    {
        return Math.Min(255, Math.Max(0, (int)Math.Round(value * 255, MidpointRounding.AwayFromZero)));
    }
    internal static bool TryParse(string input, out Color color)
    {
        color = Color.Empty;
        if (String.IsNullOrWhiteSpace(input) || input.Length > 100)
            return false;
        string s = input.Trim().ToLowerInvariant();
        if (s.StartsWith("#"))
        {
            string hex = s.Substring(1);
            if (hex.Length == 3 || hex.Length == 4)
                hex = String.Concat(hex.Select(c => new string(c, 2)));
            uint bits;
            if ((hex.Length != 6 && hex.Length != 8) ||
                !UInt32.TryParse(hex, NumberStyles.AllowHexSpecifier, Invariant, out bits))
                return false;
            if (hex.Length == 6)
                bits = (bits << 8) | 255;
            color = Color.FromArgb((int)(bits & 255), (int)(bits >> 24), (int)((bits >> 16) & 255),
                                   (int)((bits >> 8) & 255));
            return true;
        }
        if (Regex.IsMatch(s, "^[a-z]+$"))
        {
            if (s == "rebeccapurple")
            {
                color = Color.FromArgb(102, 51, 153);
                return true;
            }
            var name = Color.FromName(s.Replace("grey", "gray"));
            if (!name.IsKnownColor || name.IsSystemColor)
                return false;
            color = name;
            return true;
        }
        var function = Regex.Match(s, @"^(rgb|rgba|hsl|hsla)\(([^()]*)\)$");
        bool bare = !function.Success;
        string kind = bare ? "" : function.Groups[1].Value;
        var parts = (bare ? s : function.Groups[2].Value).Split(',').Select(p => p.Trim()).ToArray();
        if (parts.Length != 3 && parts.Length != 4)
            return false;
        if (!bare && kind.EndsWith("a") != (parts.Length == 4))
            return false;
        double a = 1, r, g, b;
        if (parts.Length == 4 && !Channel(parts[3], bare ? 255 : 1, out a))
            return false;
        if (kind.StartsWith("hsl"))
        {
            double hue, sat, light;
            if (!Double.TryParse(parts[0], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, Invariant,
                                 out hue) ||
                Double.IsInfinity(hue) || Double.IsNaN(hue) || !parts[1].EndsWith("%") || !parts[2].EndsWith("%") ||
                !Channel(parts[1], 100, out sat) || !Channel(parts[2], 100, out light))
                return false;
            double h = ((hue % 360 + 360) % 360) / 60, c = (1 - Math.Abs(2 * light - 1)) * sat;
            double x = c * (1 - Math.Abs(h % 2 - 1)), m = light - c / 2;
            r = m + (h < 1 || h >= 5 ? c : h < 2 || h >= 4 ? x : 0);
            g = m + (h < 1 ? x : h < 3 ? c : h < 4 ? x : 0);
            b = m + (h < 2 ? 0 : h < 3 ? x : h < 5 ? c : x);
        }
        else if (!Channel(parts[0], 255, out r) || !Channel(parts[1], 255, out g) || !Channel(parts[2], 255, out b))
            return false;
        color = Color.FromArgb(ByteValue(a), ByteValue(r), ByteValue(g), ByteValue(b));
        return true;
    }
    internal static readonly string[] Names = { "HEX", "RGB", "HSV", "HSL", "CMYK", "归一化 RGBA" };
    internal static string[] Formats(Color color)
    {
        double r = color.R / 255d, g = color.G / 255d, b = color.B / 255d, a = color.A / 255d;
        double v = Math.Max(r, Math.Max(g, b)), low = Math.Min(r, Math.Min(g, b));
        return new[] {
            String.Format(Invariant, "#{0:X2}{1:X2}{2:X2}", color.R, color.G, color.B) +
                (color.A == 255 ? "" : color.A.ToString("X2")),
            color.A == 255 ? String.Format(Invariant, "rgb({0}, {1}, {2})", color.R, color.G, color.B)
                           : String.Format(Invariant, "rgba({0}, {1}, {2}, {3:0.###})", color.R, color.G, color.B, a),
            String.Format(Invariant, "{0:0}°, {1:0%}, {2:0%}", color.GetHue(), v == 0 ? 0 : (v - low) / v, v),
            String.Format(Invariant, "hsl({0:0}, {1:0%}, {2:0%})", color.GetHue(), color.GetSaturation(),
                          color.GetBrightness()),
            String.Format(Invariant, "{0:0%}, {1:0%}, {2:0%}, {3:0%}", v == 0 ? 0 : 1 - r / v, v == 0 ? 0 : 1 - g / v,
                          v == 0 ? 0 : 1 - b / v, 1 - v),
            String.Format(Invariant, "{0:0.###}, {1:0.###}, {2:0.###}, {3:0.###}", r, g, b, a)
        };
    }
}
