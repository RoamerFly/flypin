"""Run image queue, cancellation and closed-window retention checks on loopback."""
import argparse
import base64
import itertools
import json
import os
import re
import subprocess
import tempfile
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from io import BytesIO
from pathlib import Path

from PIL import Image


def check_timings(rows, count, interrupted, stall):
    stages = {}
    for row in rows:
        _, request, stage, elapsed = row.split()
        number = int(request.removeprefix("request="))
        values = stages.setdefault(number, {})
        name = stage.removeprefix("stage=")
        if name in values:
            raise RuntimeError(f"Duplicate stage {name} at request {number}")
        values[name] = int(elapsed.removeprefix("ms="))
    if set(stages) != set(range(1, count + 1)):
        raise RuntimeError("Missing client timings")
    maxima = {}
    for number, values in stages.items():
        expected = ["begin", "serialize", "send", "headers"]
        if number in interrupted:
            expected += ["delta", "deadline" if stall and number == 31 else "cancelled"]
        else:
            if "delta" in values:
                expected.append("delta")
            expected += ["complete", "ui", "returned"]
        if list(values) != expected or list(values.values()) != sorted(values.values()):
            raise RuntimeError(f"Incomplete or unordered client timings at {number}: {values}")
        if number not in interrupted:
            for start, end in itertools.pairwise(expected):
                pair = f"{start}-{end}"
                maxima[pair] = max(maxima.get(pair, 0), values[end] - values[start])
    print("CLIENT_MAX_MS", " ".join(f"{key}={value}" for key, value in maxima.items()))


def check_transport(rows, count, connections, delays):
    events = {}
    for row in rows:
        prefix, request, stage, elapsed = row.split()
        if prefix != "NET":
            raise RuntimeError("Unexpected network timing row")
        values = events.setdefault(int(request.removeprefix("request=")), {})
        name = stage.removeprefix("stage=")
        if name in values:
            raise RuntimeError(f"Duplicate network stage {name} at {request}")
        values[name] = int(elapsed.removeprefix("ms="))
    if set(events) != set(range(1, count + 1)):
        raise RuntimeError("Missing network events")

    maxima = {}
    established = 0
    for number, values in events.items():
        expected = ["RequestStart"]
        if "ConnectionEstablished" in values:
            established += 1
            expected.extend(["ConnectStart", "ConnectStop", "ConnectionEstablished"])
        expected.extend(["RequestHeadersStart", "RequestHeadersStop", "RequestContentStart",
                         "RequestContentStop", "ResponseHeadersStart", "ResponseHeadersStop", "RequestStop"])
        order = [key for key in values if key != "RequestLeftQueue"]
        if order != expected or list(values.values()) != sorted(values.values()):
            raise RuntimeError(f"Incomplete network trace at {number}: {values}")
        for key, start, end in (
            ("connect", "ConnectStart", "ConnectStop"),
            ("before_headers", "RequestStart", "RequestHeadersStart"),
            ("upload", "RequestContentStart", "RequestContentStop"),
            ("wait_headers", "RequestContentStop", "ResponseHeadersStop"),
        ):
            if start in values:
                duration = values[end] - values[start]
                if duration > maxima.get(key, (-1, 0))[0]:
                    maxima[key] = (duration, number)
    if established != connections:
        raise RuntimeError(f"Client established {established}, server accepted {connections}")
    if delays:
        upload = events[31]["RequestContentStop"] - events[31]["RequestContentStart"]
        wait = events[32]["ResponseHeadersStop"] - events[32]["RequestContentStop"]
        if min(upload, wait) < 1000:
            raise RuntimeError(f"Injected delays not visible: upload={upload}, wait={wait}")
        print(f"PASS isolated upload={upload}ms response_headers={wait}ms")
    print("NET_MAX_MS", " ".join(f"{key}={ms}@{number}" for key, (ms, number) in maxima.items()))


def verify(exe, large, cycles, idle, turns=48, heap_mib=None, trace=False, stall=False, keep_alive=False, delays=False, hour=False, observe=False, slow_probe=False):
    size = (1024, 1024) if large else (320, 180)
    previous = 2 if large else 12
    calls, failures = [], []
    expected = list(range(1, 18)) + list(range(17, turns+2))
    if stall:
        expected.insert(31, 30)
    expected *= cycles or 1
    done = {i: threading.Event() for i in range(1, len(expected)+1) if i % (turns+2) in (17, 0)}
    if stall:
        done = {i: threading.Event() for i in (17, 31, len(expected))}
    prior = []
    cancelled = []

    connections = []
    completed = []

    class Handler(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1" if keep_alive else "HTTP/1.0"

        def setup(self):
            super().setup()
            connections.append(time.monotonic())
            if trace:
                print(f"ACCEPT connection={len(connections)} next={len(calls)+1}", flush=True)
            if slow_probe and len(connections) == 33:
                # Separate accepting the TCP socket from parsing the HTTP request.
                time.sleep(13.5)

        def log_message(self, *args):
            pass

        def do_POST(self):
            started = time.monotonic()
            ordinal = len(calls) + 1

            def mark(stage):
                if trace:
                    print(f"SERVER request={ordinal} stage={stage} ms={int(1000*(time.monotonic()-started))}", flush=True)

            try:
                mark("headers")
                if self.path != "/images" or self.headers.get("Authorization"):
                    raise ValueError("Unexpected endpoint or credentials")
                if delays and ordinal == 31:
                    time.sleep(1.5)
                raw = self.rfile.read(int(self.headers["Content-Length"]))
                mark("received")
                body = json.loads(raw)
                del raw
                messages = body["messages"]
                question = messages[-1]
                text, image = question["content"]
                index = int(text["text"].removeprefix("图片"))
                calls.append(index)
                ordinal = len(calls)
                cycle = (ordinal-1)//(turns+2)+1 if cycles else 0
                if (calls != expected[:len(calls)] or messages[:-1] != prior or question["role"] != "user"
                        or body["model"] != "fixture" or not body["stream"]):
                    raise ValueError(f"Wrong order or context at {index}")
                uri = image["image_url"]["url"]
                if not uri.startswith("data:image/png;base64,"):
                    raise ValueError("Missing PNG")
                if large and not 4_000_000 < len(uri) < 4_500_000:
                    raise ValueError(f"Unexpected large attachment cost {len(uri)}")
                with Image.open(BytesIO(base64.b64decode(uri.split(",", 1)[1], validate=True))) as png:
                    if png.size != size or png.convert("RGB").getpixel((0, 0)) != (index % 256, 7+cycle, 131+index//256):
                        raise ValueError(f"Wrong attachment at {index}")
                mark("validated")
                if ordinal in done:
                    if index == 17 or (stall and index == 30):
                        cancelled.append(messages)
                    else:
                        prior.clear()
                    self.send_response(200)
                    self.send_header("Content-Type", "text/event-stream")
                    self.send_header("Connection", "close")
                    self.end_headers()
                    self.wfile.write('data: {"choices":[{"delta":{"content":"正在测试"}}]}\n\n'.encode())
                    self.wfile.flush()
                    mark("partial")
                    self.connection.settimeout(105 if stall and ordinal == 31 else 10)
                    try:
                        if self.connection.recv(1):
                            raise ValueError("Unexpected client data")
                    except ConnectionResetError:
                        pass
                    mark("disconnected")
                    done[ordinal].set()
                    return
                if (index == 17 or (stall and index == 30)) and messages != cancelled.pop():
                    raise ValueError("Retry content changed")
                if delays and ordinal == 32:
                    time.sleep(1.5)
                answer = {"role": "assistant", "content": f"reply{index}"}
                prior.extend([question, answer])
                del prior[:-2 * previous]
                self.send_response(200)
                if cycles or turns>48 or (slow_probe and ordinal == 34):
                    chunks = []
                    for chunk in ("reply", str(index)):
                        event = {"choices": [{"delta": {"content": chunk}}]}
                        chunks.append(f"data: {json.dumps(event)}\n\n".encode())
                    end = b"data: [DONE]\n\n"
                    self.send_header("Content-Type", "text/event-stream")
                    if keep_alive:
                        self.send_header("Content-Length", str(sum(map(len, chunks)) + len(end)))
                    self.end_headers()
                    for offset, data in enumerate(chunks):
                        self.wfile.write(data)
                        self.wfile.flush()
                        if offset == 0 and observe:
                            mark("first_delta")
                        if slow_probe and ordinal == 34 and offset == 0:
                            time.sleep(13.5)
                        else:
                            time.sleep(1.5 if hour else .06)
                    self.wfile.write(end)
                    mark("sent")
                    if hour:
                        completed.append(time.monotonic())
                        if len(completed) % 12 == 0:
                            seconds = completed[-1] - started_session
                            print(f"SOAK replies={len(completed)} seconds={seconds:.2f} connections={len(connections)}", flush=True)
                    return
                payload = json.dumps({"choices": [{"message": answer}]}).encode()
                self.send_header("Content-Type", "application/json")
                if keep_alive:
                    self.send_header("Content-Length", str(len(payload)))
                self.end_headers()
                self.wfile.write(payload)
                mark("sent")
            except (ValueError, OSError, TypeError, KeyError, IndexError) as error:
                failures.append(repr(error))
                self.close_connection = True
                try:
                    self.send_error(500)
                except OSError:
                    pass  # The original broken connection is already recorded.

    with tempfile.TemporaryDirectory(prefix="FlyPinQueue-") as tmp, ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
        root = Path(tmp)
        sample, output = root / "sample.png", root / "output"
        Image.new("RGB", (64, 64)).save(sample)
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            env = dict(os.environ, FLYPIN_TEST_CYCLES=str(cycles), FLYPIN_TEST_IMAGE_TURNS=str(turns), FLYPIN_TEST_QUEUE_PORT=str(server.server_port),
                       FLYPIN_TEST_IMAGE_TRACE="1" if trace else "0",
                       FLYPIN_TEST_IMAGE_OBSERVE="1" if observe else "0",
                       FLYPIN_TEST_IMAGE_STALL="1" if stall else "0",
                       FLYPIN_TEST_IDLE="1" if idle else "0",
                       FLYPIN_TEST_LARGE_IMAGES="1" if large else "0")
            if os.getenv("FLYPIN_TEST_CLIENT_TRIM") == "1":
                if os.getenv("FLYPIN_CONTAINER_TEST") != "1" or "MALLOC_TRIM_THRESHOLD_" in env:
                    raise RuntimeError("Use an isolated container without a global trim override")
                env["MALLOC_TRIM_THRESHOLD_"] = "131072"
                print("CLIENT_ALLOCATOR MALLOC_TRIM_THRESHOLD_=131072", flush=True)
            if heap_mib:
                env["DOTNET_GCHeapHardLimit"] = format(heap_mib * 1024**2, "x")
            started_session = time.monotonic()
            timeout = 150 + (turns+12)*(cycles or 1) + (3*turns if hour else 0)
            try:
                run = subprocess.run([exe, "--image-queue-smoke", sample, output], check=False, env=env, timeout=timeout)
            finally:
                # Preserve the last known progress even if the outer process times out.
                for name in ("transport.txt", "stages.txt", "turns.txt", "release.txt", "failure.txt"):
                    if (output / name).exists():
                        print((output / name).read_text(encoding="utf-8"), flush=True)
            if calls != expected or not all(signal.wait(5) for signal in done.values()) or failures:
                raise RuntimeError(f"Client exit={run.returncode}, received {len(calls)} requests, disconnects {[k for k in done if done[k].is_set()]}, errors {failures}")
            run.check_returncode()
            print(f"TRANSPORT {Handler.protocol_version} requests={len(calls)} connections={len(connections)}")
            if keep_alive and len(connections) >= len(calls):
                raise RuntimeError("HTTP connection reuse not observed")
            if trace:
                rows = (output / "stages.txt").read_text().splitlines()
                check_timings(rows, len(expected), done, stall)
                network = (output / "transport.txt").read_text().splitlines()
                check_transport(network, len(expected), len(connections), delays)
            if observe:
                report = (output / "turns.txt").read_text()
                slow = re.findall(r"^SLOW request=(\d+) client=(\w+) net=(\w+) ms=(\d+)$", report, re.M)
                if slow_probe:
                    if [(n, client, net) for n, client, net, _ in slow] != [
                        ("33", "send", "RequestContentStart"), ("34", "delta", "RequestStop")
                    ] or any(int(ms) < 11900 for *_, ms in slow):
                        raise RuntimeError(f"Wrong slow-request snapshots: {slow}")
                    print("PASS both slow requests recovered in place, before header parsing and after first SSE delta")
                elif slow:
                    raise RuntimeError(f"Slow requests recovered but exceeded 12 s: {slow}")
            if heap_mib:
                samples = [line for line in (output / "turns.txt").read_text().splitlines() if line.startswith("IMAGE ")]
                if len(samples) != turns//12*(cycles or 1) or any(f" limit={heap_mib * 1024**2} " not in line for line in samples):
                    raise RuntimeError("GC heap limit not observed")
            if hour:
                if len(completed) != 1200 or completed[-1] - started_session < 3600:
                    raise RuntimeError("Incomplete one-hour session")
                print(f"PASS one-hour image session seconds={completed[-1]-started_session:.2f}")
            print(f"PASS {turns*(cycles or 1)} image replies, {previous}-turn history, exact retry, queued draft, stop and close disconnects")
        finally:
            server.shutdown()
            thread.join()


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("exe", type=Path)
    parser.add_argument("--large", action="store_true")
    parser.add_argument("--cycles", type=int, default=0, help="3-100 slow streaming sessions with natural GC")
    parser.add_argument("--idle", action="store_true", help="sample natural idle for 30 s, then compact as a control")
    parser.add_argument("--turns", type=int, default=48, help="48-1200 replies per window, multiple of 12")
    parser.add_argument("--heap-mib", type=int, help="managed heap limit in MiB for the test client only")
    parser.add_argument("--trace", action="store_true", help="log request ordinals and elapsed stage timings")
    parser.add_argument("--observe", action="store_true", help="record the 12 s watchdog and observe the same request through the app deadline")
    parser.add_argument("--slow-probe", action="store_true", help="pause before parsing headers and after one SSE delta for 13.5 s each")
    parser.add_argument("--stall", action="store_true", help="hold request 31 until the real 90 s deadline, then verify retry")
    parser.add_argument("--keep-alive", action="store_true", help="use HTTP/1.1 with response lengths and verify reuse")
    parser.add_argument("--delays", action="store_true", help="delay body reads and response headers separately by 1.5 seconds")
    parser.add_argument("--hour", action="store_true", help="one window, 1200 large image replies streamed over at least one hour")
    args = parser.parse_args()
    if args.slow_probe:
        if args.keep_alive or not args.large:
            parser.error("--slow-probe requires --large and fresh HTTP/1.0 connections")
        args.observe = True
    if args.observe:
        if args.cycles or args.hour or args.stall or args.delays:
            parser.error("--observe requires one session without other delay tests")
        args.trace = True
    if args.hour:
        if args.cycles or args.stall or args.delays or args.turns not in (48, 1200):
            parser.error("--hour runs one uninterrupted 1200-turn session")
        args.turns = 1200
        args.large = True
        args.trace = True
    if args.delays and (args.stall or not args.large):
        parser.error("--delays requires --large and cannot be combined with --stall")
    if args.stall and args.cycles:
        parser.error("--stall requires a single session")
    if args.turns % 12 or not 48 <= args.turns <= 1200:
        parser.error("Expected 48-1200 turns in groups of 12")
    if args.heap_mib is not None and not 96 <= args.heap_mib <= 4096:
        parser.error("Expected 96-4096 MiB")
    if args.idle and not args.cycles:
        parser.error("--idle requires --cycles")
    if args.cycles and not 3 <= args.cycles <= 100:
        parser.error("Expected 3-100 cycles")
    verify(args.exe.resolve(strict=True), args.large, args.cycles, args.idle, args.turns, args.heap_mib, args.trace or args.stall or args.delays, args.stall, args.keep_alive, args.delays, args.hour, args.observe, args.slow_probe)
