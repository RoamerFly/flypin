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
return 0;
