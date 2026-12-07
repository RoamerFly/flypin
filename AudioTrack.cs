using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;

internal sealed class AudioTrack : IDisposable
{
    public readonly string PathName;
    public readonly DateTime StartUtc;
    MMDevice device;
    WasapiCapture capture;
    WasapiOut keepAlive;
    WaveFileWriter writer;
    readonly ManualResetEvent ended = new ManualResetEvent(false);
    Exception failure;
    bool started;
    long recordedBytes;
    internal bool Interrupted { get { return started && ended.WaitOne(0); } }
    internal bool HasSamples { get { return Interlocked.Read(ref recordedBytes) > 0; } }

    public static AudioTrack Open(bool system, string deviceId = null)
    {
        // RecordingStopped must be delivered even while the UI is waiting for finalization.
        return Task.Run(() => new AudioTrack(system, deviceId)).GetAwaiter().GetResult();
    }

    AudioTrack(bool system, string deviceId)
    {
        PathName = Path.Combine(Portable.Temp, "audio-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            var direction = system ? DataFlow.Render : DataFlow.Capture;
            using (var devices = new MMDeviceEnumerator())
                device = string.IsNullOrEmpty(deviceId) ? devices.GetDefaultAudioEndpoint(direction, Role.Multimedia)
                                                       : devices.GetDevice(deviceId);
            capture = system ? (WasapiCapture) new WasapiLoopbackCapture(device) : new WasapiCapture(device);
            if (system)
            {
                // Keep the endpoint clock running during quiet passages in loopback recordings.
                keepAlive = new WasapiOut(device, AudioClientShareMode.Shared, false, 100);
                keepAlive.Init(new BufferedWaveProvider(capture.WaveFormat));
                keepAlive.Play();
            }
            writer = new WaveFileWriter(PathName, capture.WaveFormat);
            capture.DataAvailable += (s, e) =>
            {
                writer.Write(e.Buffer, 0, e.BytesRecorded);
                Interlocked.Add(ref recordedBytes, e.BytesRecorded);
            };
            capture.RecordingStopped += (s, e) =>
            {
                failure = e.Exception;
                ended.Set();
            };
            StartUtc = DateTime.UtcNow;
            capture.StartRecording();
            started = true;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Finish()
    {
        if (!started)
            return;
        if (!ended.WaitOne(0)) capture.StopRecording();
        if (!ended.WaitOne(8000))
            throw new TimeoutException("音频设备未及时停止。");
        started = false;
        writer.Dispose();
        writer = null;
        if (failure != null)
            throw new IOException("音频设备录制中断。", failure);
    }

    public void Dispose()
    {
        try
        {
            if (capture != null)
                capture.Dispose();
            if (keepAlive != null)
                keepAlive.Dispose();
            if (device != null)
                device.Dispose();
            if (writer != null)
                writer.Dispose();
        }
        finally
        {
            ended.Dispose();
            if (File.Exists(PathName))
                File.Delete(PathName);
        }
    }
}
