if (!OperatingSystem.IsWindows()) return 2;
var devices = CameraDevices.ParseDevices("""
    [dshow @ 1] "摄像头 A" (video)
    [dshow @ 1]   Alternative name "@device_pnp_a"
    [dshow @ 1] "摄像头 A" (video)
    [dshow @ 1]   Alternative name "@device_pnp_b"
    [dshow @ 1] "麦克风" (audio)
    [dshow @ 1]   Alternative name "@device_pnp_c"
    [dshow @ 1] "unknown" (none)
    [dshow @ 1]   Alternative name "@device_sw_d"
    [dshow @ 1] "虚拟相机" (none)
    [dshow @ 1]   Alternative name "@device_sw_{860bb310-test}"
    [dshow @ 1] "invalid" (video)
    [dshow @ 1]   Alternative name "@device_test:audio=other"
    """);
if (devices.Count != 3 || devices["@device_pnp_a"] != "摄像头 A" ||
    devices["@device_pnp_b"] != "摄像头 A" || devices["@device_sw_{860bb310-test}"] != "虚拟相机")
    throw new InvalidDataException();
Console.WriteLine("PASS camera IDs, duplicate labels, category fallback, audio and invalid ID exclusion");
const string empty = "[dshow @ 123] Could not enumerate video devices (or none found).";
const string audio = """
    [dshow @ 1] "麦克风" (audio)
    [dshow @ 1]   Alternative name "@device_pnp_c"
    """;
const string camera = """
    [dshow @ 1] "摄像头 A" (video)
    [dshow @ 1]   Alternative name "@device_pnp_a"
    """;
// FFmpeg may annotate the DirectShow listing with its input index.
string indexed = (camera + "\r\n" + audio).Replace("[dshow @ 1]", "[in#0 @ 000002337e1bba00]");
var realFormat = CameraDevices.ParseDevices(indexed + "\r\nError opening input file dummy.");
if (realFormat.Count != 1 || realFormat["@device_pnp_a"] != "摄像头 A")
    throw new InvalidDataException("Input-index camera listing failed");
Console.WriteLine("PASS indexed DirectShow input, microphone excluded");
foreach (string listing in new[] { empty, audio, empty + "\r\n" + audio })
    if (CameraDevices.ParseDevices(listing + "\r\nError opening input file dummy.\r\n").Count != 0)
        throw new InvalidDataException("Audio-only or empty report offered a camera");
foreach (string listing in new[]
{
    indexed + "\n[in#0 @ 1] \"摄像头 B\" (video)",
    camera.Replace("dshow", "unrelated"),
    "", "Unknown input format: 'dshow'", "Error opening input file dummy.",
    "[dshow @ 1] Could not enumerate system devices.\n" + audio,
    camera + "\n[dshow @ 1] \"摄像头 A\" (vid",
    camera + "\n[dshow @ 1] \"摄像头 A\" (video)",
    "[dshow @ 1] \"摄像头 A\" (video)\n" + audio,
    camera + "\n[dshow @ 1]   Alternative name \"@device_pnp_orphan\""
})
{
    try { CameraDevices.ParseDevices(listing); }
    catch (IOException e) when (e.Message == "摄像头列表读取失败，请刷新设备后重试。") { continue; }
    throw new InvalidDataException("Unverified camera list accepted");
}
Console.WriteLine("PASS empty and audio-only listings, malformed and partial DirectShow reports rejected");
return 0;
