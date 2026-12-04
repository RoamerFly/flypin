using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using NAudio.CoreAudioApi;

internal sealed class RecordingOptions
{
    public bool SystemAudio, Microphone, Quick, InputCues;
    public string Camera, SystemAudioId, MicrophoneId;
    public int Corner;
    sealed class Device
    {
        public string Label, Id;
    }

    static List<Device> SoundDevices(DataFlow flow)
    {
        var result = new List<Device> { new Device { Label = "Windows 默认设备" } };
        using (var devices = new MMDeviceEnumerator())
            foreach (var device in devices.EnumerateAudioEndPoints(flow, DeviceState.Active))
                using (device) result.Add(new Device { Label = device.FriendlyName, Id = device.ID });
        return result;
    }

    static List<Device> Cameras()
    {
        var list = new List<Device> { new Device { Label = "关闭摄像头" } };
        var info = new ProcessStartInfo(Portable.Tool("ffmpeg"), "-hide_banner -list_devices true -f dshow -i dummy") {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        Portable.ConfigureProcess(info);
        using (var proc = Process.Start(info))
        {
            var read = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(7000))
            {
                proc.Kill();
                proc.WaitForExit();
                throw new TimeoutException("摄像头枚举超时");
            }
            Device current = null;
            foreach (string line in read.Result.Split('\n'))
            {
                var name = Regex.Match(line, "\"([^\"]+)\" \\((video|none|audio)\\)");
                if (name.Success)
                {
                    current = null;
                    if (name.Groups[2].Value == "video" || name.Groups[2].Value == "none")
                        current = new Device { Label = name.Groups[1].Value, Id = name.Groups[1].Value };
                    if (current != null && name.Groups[2].Value == "video")
                        list.Add(current);
                }
                else if (current != null)
                {
                    var alt = Regex.Match(line, "Alternative name \"([^\"]+)\"");
                    if (alt.Success)
                    {
                        current.Id = alt.Groups[1].Value;
                        if (!list.Contains(current) &&
                            current.Id.IndexOf("860BB310", StringComparison.OrdinalIgnoreCase) >= 0)
                            list.Add(current);
                        current = null;
                    }
                }
            }
        }
        return list;
    }

    public static RecordingOptions Choose(Form owner)
    {
        using (var dialog =
                   new AuroraWindow { Banner = "录制选项", Text = "录制选项", ClientSize = new Size(455, 365),
                              FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                              StartPosition = FormStartPosition.CenterParent, BackColor = Aurora.Night,
                              ForeColor = Aurora.Light, Font = owner.Font, Icon = owner.Icon })
        {
            var system = new ToggleSwitch { Text = "系统声音", Name = "systemAudio" };
            var mic = new ToggleSwitch { Text = "麦克风", Name = "microphone" };
            var outputs = SoundDevices(DataFlow.Render);
            var inputs = SoundDevices(DataFlow.Capture);
            var systemPicker = new JadeSelect(outputs.ConvertAll(d => d.Label).ToArray()) {
                Name = "systemAudioDevice", AccessibleName = "系统声音设备", Bounds = new Rectangle(147, 10, 286, 34), Enabled = false };
            var micPicker = new JadeSelect(inputs.ConvertAll(d => d.Label).ToArray()) {
                Name = "microphoneDevice", AccessibleName = "麦克风设备", Bounds = new Rectangle(147, 53, 286, 34), Enabled = false };
            system.CheckedChanged += (s,e) => systemPicker.Enabled = system.Checked;
            mic.CheckedChanged += (s,e) => micPicker.Enabled = mic.Checked;
            var hint = new Label { Text = "同时勾选可混录两路声音，MP4 保留音轨。", Bounds = new Rectangle(18, 95, 415, 26) };
            var load = new SoftButton { Name = "loadCameras", Text = "选择摄像头…", Bounds = new Rectangle(18, 124, 415, 36) };
            var corner =
                new JadeSelect("画中画 · 右下角", "画中画 · 左下角", "画中画 · 右上角",
                               "画中画 · 左上角") { Name = "cameraCorner", Bounds = new Rectangle(18, 170, 415, 35), Enabled = false };
            var start = new SoftButton { Text = "开始录制", Primary = true, DialogResult = DialogResult.OK,
                                         Bounds = new Rectangle(289, 307, 144, 36) };
            var cancel = new SoftButton { Text = "取消", DialogResult = DialogResult.Cancel,
                                          Bounds = new Rectangle(166, 307, 104, 36) };
            var quick = new JadeCheck { Text = "快速 MP4 · 优先硬件编码，停止后直接保存",
                                       Bounds = new Rectangle(18, 255, 415, 36) };
            var cues = new JadeCheck { Name = "inputCues", Text = "显示点击和快捷键提示",
                Bounds = new Rectangle(18, 213, 415, 36) };
            dialog.Controls.Add(quick);
            dialog.Controls.Add(cues);
            JadeSelect cameras = null;
            List<Device> devices = null;
            var sysLabel = new Label { Text = system.Text, AutoSize = true, Location = new Point(18, 20) };
            var micLabel = new Label { Text = mic.Text, AutoSize = true, Location = new Point(18, 63) };
            system.Bounds = new Rectangle(79, 12, 62, 32);
            mic.Bounds = new Rectangle(79, 55, 62, 32);
            sysLabel.Click += (s, e) => system.Checked = !system.Checked;
            micLabel.Click += (s, e) => mic.Checked = !mic.Checked;
            dialog.Controls.AddRange(
                new Control[] { sysLabel, micLabel, system, mic, systemPicker, micPicker, hint, load, corner, start, cancel });
            dialog.AcceptButton = start;
            dialog.CancelButton = cancel;
            load.Click += async (s, e) =>
            {
                load.Enabled = false;
                load.Text = "正在读取设备…";
                try
                {
                    devices = await Task.Run(() => Cameras());
                    if (dialog.IsDisposed || !dialog.Visible)
                        return;
                    if (devices.Count == 1)
                    {
                        load.Text = "未发现摄像头，点击重试";
                        load.Enabled = true;
                        return;
                    }
                    cameras = new JadeSelect(devices.ConvertAll(d => d.Label).ToArray()) { Name = "cameraDevice", Bounds = load.Bounds };
                    cameras.SelectedIndexChanged += (sender, args) => corner.Enabled = cameras.SelectedIndex > 0;
                    load.Hide();
                    dialog.Controls.Add(cameras);
                    cameras.Focus();
                    cameras.OpenOptions();
                }
                catch (Exception ex)
                {
                    if (dialog.IsDisposed || !dialog.Visible)
                        return;
                    load.Text = "重新读取摄像头";
                    load.Enabled = true;
                    hint.Text = ex.Message;
                }
            };
            if (dialog.ShowDialog(owner) != DialogResult.OK)
                return null;
            return new RecordingOptions { Quick = quick.Checked, SystemAudio = system.Checked, Microphone = mic.Checked,
                                          SystemAudioId = outputs[Math.Max(0,systemPicker.SelectedIndex)].Id,
                                          MicrophoneId = inputs[Math.Max(0,micPicker.SelectedIndex)].Id, InputCues = cues.Checked,
                                          Camera = cameras == null ? null : devices[cameras.SelectedIndex].Id,
                                          Corner = corner.SelectedIndex };
        }
    }
}
