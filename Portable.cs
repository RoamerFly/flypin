using System;
using System.IO;

internal static class Portable
{
    internal static readonly string Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "env");
    internal static readonly string Bin = Path.Combine(Root, "bin"), Data = Path.Combine(Root, "data"),
                                    Temp = Path.Combine(Root, "temp");
    internal static void Prepare()
    {
        foreach (string d in new[] { Bin, Data, Temp })
            Directory.CreateDirectory(d);
    }
    internal static void ConfigureProcess(System.Diagnostics.ProcessStartInfo info)
    {
        info.WorkingDirectory = Root;
        info.EnvironmentVariables["TEMP"] = Temp;
        info.EnvironmentVariables["TMP"] = Temp;
    }
    internal static string Tool(string name)
    {
        string file = Path.Combine(Bin, name + ".exe");
        if (!File.Exists(file) && name == "ffmpeg" &&
            File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "install-recording.cmd")))
            throw new FileNotFoundException("请先运行 FlyPin.exe 同级的 install-recording.cmd 安装录屏组件。");
        if (!File.Exists(file))
            throw new FileNotFoundException("需要便携组件：" + file +
                                            "。请将对应的 Windows 可执行文件随程序放入 env\\bin。");
        return file;
    }
}
