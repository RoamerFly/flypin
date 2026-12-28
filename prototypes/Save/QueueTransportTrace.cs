using System.Diagnostics;
using System.Diagnostics.Tracing;

namespace FlyPin.Desktop;

// Installed only for the isolated, serial, loopback image queue fixture.
// Event payloads can contain endpoint and exception details. Never log them.
internal sealed class QueueTransportTrace : EventListener
{
    private readonly object gate = new();
    private readonly Stopwatch elapsed = new();
    private readonly string path;
    private int request;
    private string last = "none";

    internal QueueTransportTrace(string output)
    {
        path = Path.Combine(output, "transport.txt");
    }

    internal void Begin(int number)
    {
        lock (gate)
        {
            request = number;
            last = "none";
            elapsed.Restart();
        }
    }

    internal void Snapshot(string report, string client)
    {
        lock (gate)
        {
            File.AppendAllText(report, $"SLOW request={request} client={client} net={last} ms={elapsed.ElapsedMilliseconds}\n");
        }
    }

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name is "System.Net.Sockets" or "System.Net.Http")
            EnableEvents(source, EventLevel.Informational);
    }

    protected override void OnEventWritten(EventWrittenEventArgs data)
    {
        // A listener can be called during construction. Ignore startup events
        // and connection shutdowns that might belong to an earlier request.
        if (path == null || data.EventName is not ("RequestStart" or "ConnectStart" or
            "ConnectStop" or "ConnectFailed" or "ConnectionEstablished" or "RequestLeftQueue" or
            "RequestHeadersStart" or "RequestHeadersStop" or "RequestContentStart" or
            "RequestContentStop" or "ResponseHeadersStart" or "ResponseHeadersStop" or
            "RequestFailed" or "RequestStop")) return;
        lock (gate)
        {
            if (request == 0) return;
            last = data.EventName;
            File.AppendAllText(path, $"NET request={request} stage={data.EventName} ms={elapsed.ElapsedMilliseconds}\n");
        }
    }
}
