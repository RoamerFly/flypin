"""Build FlyPin's three recording programs for macOS 13 from Linux.

This is a separate engineering build, never a substitute for the native SDK
build, Developer ID signing, or a real launch. No fixture defines are enabled.
"""
from pathlib import Path
import hashlib
import os
import plistlib
import struct
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
SOURCE = HERE.parents[1] / "prototypes/Recording"
ARCHES = {"osx-arm64": "arm64", "osx-x64": "x86_64"}
PROGRAMS = ("Capture", "Microphone", "Camera")

# Text-based linker interfaces for system libraries, not runtime shims.
# ld64 rejects missing symbols. Do not enable flat namespaces or dynamic_lookup.
INTERFACES = {
    "objc": ("NSObject", """
        _objc_empty_cache objc_alloc objc_alloc_init objc_allocWithZone objc_opt_new
        objc_opt_class objc_opt_self objc_opt_isKindOfClass objc_opt_respondsToSelector
        objc_msgSend objc_msgSend_stret objc_msgSendSuper2 objc_msgSendSuper2_stret
        objc_autorelease objc_autoreleasePoolPush objc_autoreleasePoolPop
        objc_autoreleaseReturnValue objc_retainAutoreleasedReturnValue
        objc_retainAutoreleaseReturnValue objc_retainAutorelease objc_retainBlock
        objc_unsafeClaimAutoreleasedReturnValue objc_enumerationMutation
        objc_getProperty objc_setProperty_atomic objc_setProperty_nonatomic
        objc_setProperty_nonatomic_copy objc_storeStrong objc_release objc_retain
        __objc_personality_v0
    """),
    "Foundation": ("""
        NSString NSNumber NSArray NSDictionary NSMutableDictionary NSMutableArray NSData
        NSMutableData NSDate NSRunLoop NSJSONSerialization NSProcessInfo NSError
    """, ""),
    "AppKit": ("NSApplication", "NSApp"),
    "CoreFoundation": ("", "CFRelease __CFConstantStringClassReference __NSArray0__"),
    "ScreenCaptureKit": ("SCShareableContent SCContentFilter SCStreamConfiguration SCStream",
                         "SCStreamFrameInfoStatus"),
    "CoreGraphics": ("", """
        CGPreflightScreenCaptureAccess CGRequestScreenCaptureAccess CGDisplayBounds
        CGRectEqualToRect CGRectIsEmpty CGRectGetMidX CGRectGetMidY
        CGColorSpaceCreateWithName CGColorSpaceRelease kCGColorSpaceSRGB
    """),
    "CoreMedia": ("", """
        CMSampleBufferIsValid CMSampleBufferDataIsReady CMSampleBufferGetSampleAttachmentsArray
        CMSampleBufferGetImageBuffer CMSampleBufferGetFormatDescription
        CMAudioFormatDescriptionGetStreamBasicDescription CMSampleBufferGetNumSamples
        CMSampleBufferGetAudioBufferListWithRetainedBlockBuffer CMSampleBufferGetPresentationTimeStamp
        CMSampleBufferGetDataBuffer CMBlockBufferGetDataLength CMBlockBufferCopyDataBytes
        CMTimeGetSeconds CMTimeMake CMClockGetHostTimeClock CMClockGetTime
    """),
    "CoreVideo": ("", """
        CVPixelBufferGetPixelFormatType CVPixelBufferGetWidth CVPixelBufferGetHeight
        CVPixelBufferLockBaseAddress CVPixelBufferUnlockBaseAddress CVPixelBufferGetBaseAddress
        CVPixelBufferGetBytesPerRow kCVPixelBufferPixelFormatTypeKey
    """),
    "CoreImage": ("CIContext CIImage", "kCIContextCacheIntermediates kCIFormatRGBA8"),
    "AVFoundation": ("""
        AVCaptureDevice AVCaptureDeviceDiscoverySession AVCaptureDeviceInput AVCaptureSession
        AVCaptureAudioDataOutput AVCaptureVideoDataOutput
    """, """
        AVCaptureDeviceTypeBuiltInMicrophone AVCaptureDeviceTypeBuiltInWideAngleCamera
        AVCaptureDeviceTypeExternalUnknown AVMediaTypeVideo AVMediaTypeAudio
        AVCaptureSessionPreset640x480 AVFormatIDKey AVSampleRateKey AVNumberOfChannelsKey
        AVLinearPCMBitDepthKey AVLinearPCMIsFloatKey AVLinearPCMIsBigEndianKey AVLinearPCMIsNonInterleaved
    """)
}


def interfaces(work, arch):
    for framework, (classes, symbols) in INTERFACES.items():
        location = f"/System/Library/Frameworks/{framework}.framework/Versions/A/{framework}"
        if framework == "objc":
            location = "/usr/lib/libobjc.A.dylib"
        elif framework in ("Foundation", "AppKit"):
            location = location.replace("/Versions/A/", "/Versions/C/")
        spec = work / (framework + ".tbd")
        names = ["_" + name for name in symbols.split()]
        for name in classes.split():
            names.extend(("_OBJC_CLASS_$_" + name, "_OBJC_METACLASS_$_" + name))
        spec.write_text(f"""--- !tapi-tbd
tbd-version: 4
targets: [ {arch}-macos ]
install-name: '{location}'
exports:
  - targets: [ {arch}-macos ]
    symbols: [ {', '.join(names)} ]
...
""", encoding="ascii")
        yield spec


def inspect(file, arch, helper):
    """Reject wrong Mach-O type, missing frameworks/usage text and non-macOS builds."""
    data = file.read_bytes()
    magic, cpu, _, kind, count, limit, flags, _ = struct.unpack_from("<8I", data)
    expected_cpu = 0x100000c if arch == "arm64" else 0x1000007
    if magic != 0xfeedfacf or cpu != expected_cpu or kind != 2 or not flags & 0x80 or not flags & 1:
        raise ValueError(f"Unexpected Mach-O type or unresolved symbols in {file}")
    offset = 32
    frameworks = set()
    platform = signature = False
    for _ in range(count):
        code, size = struct.unpack_from("<II", data, offset)
        if code == 0xc:
            start = offset + struct.unpack_from("<I", data, offset + 8)[0]
            name = data[start:data.index(b"\0", start)].decode()
            if not name.startswith(("/System/Library/Frameworks/", "/usr/lib/")):
                raise ValueError(f"Unexpected library {name}")
            frameworks.add(Path(name).name)
        elif code == 0x32:
            platform = struct.unpack_from("<II", data, offset + 8) == (1, 13 << 16)
        elif code == 0x1d:
            start, length = struct.unpack_from("<II", data, offset + 8)
            signature = length > 0 and start + length <= len(data)
        offset += size
    framework = "ScreenCaptureKit" if helper == "Capture" else "AVFoundation"
    if (offset != limit + 32 or not platform or (arch == "arm64" and not signature)
            or not {framework, "CoreMedia", "Foundation", "libobjc.A.dylib", "libSystem.B.dylib"} <= frameworks):
        raise ValueError(f"Missing target metadata in {file}: {frameworks}")
    if helper != "Capture":
        info = (SOURCE / (helper + ".plist")).read_bytes()
        if info not in data or not plistlib.loads(info).get("NS" + helper + "UsageDescription"):
            raise ValueError(f"Missing permission notice in {file}")


def compile_helpers(rid, dest, toolchain):
    arch = ARCHES[rid]
    lib = toolchain / "ziglang/lib/libc"
    llvm = toolchain / "tools/usr/lib/llvm-20/bin"
    env = dict(os.environ, LD_LIBRARY_PATH=str(toolchain / "tools/usr/lib/x86_64-linux-gnu"))
    with tempfile.TemporaryDirectory(prefix="flypin-objc-") as tmp:
        work = Path(tmp)
        imports = list(interfaces(work, arch))
        # Redirect only the imported framework headers. Keep the upstream .m
        # files, permission strings, callbacks and capture code unchanged.
        frameworks = ["Cocoa", "ScreenCaptureKit", "AudioToolbox", "AVFoundation", "CoreMedia", "CoreVideo", "CoreImage"]
        for name in frameworks:
            (work / name).mkdir()
            (work / name / f"{name}.h").write_text(
                '#include "Common.h"\n#include "Media.h"\n#include "Screen.h"\n'
                '#undef __MAC_OS_X_VERSION_MAX_ALLOWED\n#define __MAC_OS_X_VERSION_MAX_ALLOWED 130000\n',
                encoding="ascii")
        errors = []
        for helper in PROGRAMS:
            source = SOURCE / f"mac_{helper.lower()}.m"
            obj = work / (helper + ".o")
            binary = work / ("FlyPin." + helper)
            sections = [] if helper == "Capture" else [
                "-sectcreate", "__TEXT", "__info_plist", SOURCE / (helper + ".plist")]
            try:
                subprocess.run([
                    llvm / "clang", "-target", f"{arch}-apple-macosx13.0", "-O2",
                    "-fblocks", "-fobjc-arc", "-nostdlibinc", "-isystem", lib / "include/any-macos-any",
                    "-I", work, "-I", HERE, "-Werror=implicit-function-declaration",
                    "-c", source, "-o", obj], check=True, env=env)
                subprocess.run([
                    llvm / "ld64.lld", "-arch", arch, "-platform_version", "macos", "13.0", "13.0",
                    "-dead_strip_dylibs", "-adhoc_codesign", "-o", binary, obj, *sections,
                    lib / "darwin/libSystem.tbd", *imports], check=True, env=env)
                inspect(binary, arch, helper)
            except (subprocess.CalledProcessError, ValueError) as error:
                print(error, flush=True)
                errors.append(helper)
        if errors:
            raise RuntimeError(f"{rid} helper build failed: {errors}")
        dest.mkdir(parents=True, exist_ok=True)
        for helper in PROGRAMS:
            tool = dest / ("FlyPin." + helper)
            with tool.open("xb") as output:
                output.write((work / tool.name).read_bytes())
            tool.chmod(0o755)
            print(arch, tool.name, tool.stat().st_size, hashlib.sha256(tool.read_bytes()).hexdigest(), flush=True)
