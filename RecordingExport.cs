using System;
using System.Globalization;
using System.IO;

// Independent of windowing, capture devices and the process launcher.
internal static class RecordingExport
{
    internal const int Fps = 12;

    static string Num(double value)
    {
        return value.ToString("0.########", CultureInfo.InvariantCulture);
    }

    static string Quote(string value)
    {
        return "\"" + value + "\"";
    }

    internal static string Arguments(string manifest, string temp, int first, int end, double speed,
                                     bool hasAudio, string decorations, bool stripFps)
    {
        if (first < 0 || end <= first || double.IsNaN(speed) || speed < 0.25 || speed > 4)
            throw new ArgumentException("Invalid recording range or speed.");
        string ext = Path.GetExtension(temp).ToLowerInvariant();
        string rate = Num(Fps * speed);
        string filter = "[0:v]trim=start_frame=" + first + ":end_frame=" + end + ",settb=1/48000,setpts=N/(" + rate +
                        "*TB)" + (stripFps ? ":strip_fps=1" : "");
        // FFmpeg 6 retains input frame durations after setpts. At 4x the CFR
        // muxer otherwise repeats three leading frames and drops the tail.
        if (!stripFps) filter += ",fps=" + rate + ":eof_action=pass";
        filter += decorations;
        string codec;
        switch (ext)
        {
        case ".mp4":
            filter += ",pad=ceil(iw/2)*2:ceil(ih/2)*2[v]";
            codec = "-c:v libx264 -preset veryfast -crf 18 -pix_fmt yuv420p -movflags +faststart";
            break;
        case ".gif":
            filter += ",split[x][y];[x]palettegen=stats_mode=single[p];[y][p]paletteuse=new=1[v]";
            codec = "-loop 0";
            break;
        case ".webp":
            filter += "[v]";
            codec = "-c:v libwebp_anim -quality 80 -loop 0";
            break;
        default:
            throw new ArgumentException("选择 MP4、GIF 或 WebP。");
        }
        string audio = "-an";
        if (ext == ".mp4" && hasAudio)
        {
            string tempo = speed < 0.5 ? "atempo=0.5,atempo=" + Num(speed / 0.5)
                           : speed > 2 ? "atempo=2,atempo=" + Num(speed / 2)
                                       : "atempo=" + Num(speed);
            filter += ";[0:a]atrim=start=" + Num(first / (double)Fps) + ":end=" + Num(end / (double)Fps) +
                      ",asetpts=PTS-STARTPTS," + tempo + ",apad[a]";
            audio = "-map \"[a]\" -c:a aac -b:a 160k";
        }
        return "-f concat -safe 1 -i " + Quote(manifest) + " -filter_complex " + Quote(filter) +
               " -map \"[v]\" " + audio + " -r " + rate + " -fps_mode cfr " + codec + " -t " +
               Num((end - first) / (Fps * speed)) + " " + Quote(temp);
    }
}
