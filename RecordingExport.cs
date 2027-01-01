using System;
using System.Globalization;
using System.IO;

// Independent of windowing, capture devices and the process launcher.
internal static class RecordingExport
{
    internal const int Fps = 12;

    // These names also identify the selected encoder in the fast export reply.
    // Never accept codec names or encoder arguments from the control pipe.
    internal enum H264 { libx264, h264_nvenc, h264_qsv, h264_amf, h264_videotoolbox }

    internal static string VideoOptions(H264 encoder)
    {
        switch (encoder)
        {
        case H264.libx264: return "-c:v libx264 -preset veryfast -crf 18 -pix_fmt yuv420p";
        case H264.h264_nvenc: return "-c:v h264_nvenc -preset p3 -cq 20 -pix_fmt yuv420p";
        case H264.h264_qsv: return "-c:v h264_qsv -global_quality 20 -pix_fmt nv12";
        case H264.h264_amf: return "-c:v h264_amf -b:v 6M -pix_fmt nv12";
        case H264.h264_videotoolbox: return "-c:v h264_videotoolbox -allow_sw 0 -b:v 6M -pix_fmt yuv420p";
        default: throw new ArgumentOutOfRangeException("encoder");
        }
    }

    static string Num(double value)
    {
        return value.ToString("0.########", CultureInfo.InvariantCulture);
    }

    static string Quote(string value)
    {
        return "\"" + value + "\"";
    }

    internal static string Arguments(string manifest, string temp, int first, int end, double speed,
                                     bool hasAudio, string decorations, bool stripFps, bool ink = false)
    {
        return Build(manifest, temp, first, end, speed, hasAudio, decorations, stripFps, ink, H264.libx264);
    }

    internal static string SessionArguments(string manifest, string temp, int frames, bool hasAudio,
                                             bool stripFps, bool ink, H264 encoder = H264.libx264)
    {
        return Build(manifest, temp, 0, frames, 1, hasAudio, "", stripFps, ink, encoder);
    }

    static string Build(string manifest, string temp, int first, int end, double speed,
                        bool hasAudio, string decorations, bool stripFps, bool ink, H264 encoder)
    {
        if (first < 0 || end <= first || double.IsNaN(speed) || speed < 0.25 || speed > 4)
            throw new ArgumentException("Invalid recording range or speed.");
        string ext = Path.GetExtension(temp).ToLowerInvariant();
        string rate = Num(Fps * speed);
        string inputs = "-f concat -safe 1 -i " + Quote(manifest);
        string filter = "[0:v]";
        if (ink)
        {
            inputs += " -f concat -safe 1 -protocol_whitelist file -c:v png -err_detect crccheck+explode -i ink.ffconcat";
            // Compose at the original 12 fps before trimming or retiming. Each
            // PNG refers to an absolute recording frame, including a clear.
            filter += "settb=1/" + Num(Fps) + ",setpts=N[raw];[1:v:0]settb=1/" + Num(Fps) +
                      ",setpts=PTS-STARTPTS,format=rgba,pad=ceil(iw/2)*2:ceil(ih/2)*2:color=black@0[layer];" +
                      "[raw][layer]overlay=0:0:eof_action=repeat:repeatlast=1:shortest=0:format=yuv420,";
        }
        filter += "trim=start_frame=" + first + ":end_frame=" + end + ",settb=1/48000,setpts=N/(" + rate +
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
            codec = VideoOptions(encoder) + " -movflags +faststart";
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
            // Even at 1x the tempo filter can discard the first 1024 samples.
            // Matroska rounds each segment to milliseconds. Rebuild the
            // continuous trimmed PCM timeline in exact sample units before AAC.
            string tempo = speed < 0.5 ? "atempo=0.5,atempo=" + Num(speed / 0.5)
                           : speed > 2 ? "atempo=2,atempo=" + Num(speed / 2)
                                       : "atempo=" + Num(speed);
            filter += ";[0:a]atrim=start=" + Num(first / (double)Fps) + ":end=" + Num(end / (double)Fps) +
                      ",asettb=1/sr,asetpts=N" + (speed == 1 ? "" : "," + tempo) + ",apad[a]";
            audio = "-map \"[a]\" -c:a aac -b:a 160k";
        }
        return inputs + " -filter_complex " + Quote(filter) +
               " -map \"[v]\" " + audio + " -r " + rate + " -fps_mode cfr " + codec + " -t " +
               Num((end - first) / (Fps * speed)) + " " + Quote(temp);
    }
}
