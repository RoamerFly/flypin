using System.Buffers;
using System.Text.Json.Serialization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace FlyPin.Desktop;

internal sealed record ChatConnection(Uri Address, string Model, string Token)
{
    public override string ToString() => Model;

    internal static ChatConnection Create(string address, string model, string token)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
            !(uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback))
            throw new ArgumentException("请输入完整 HTTPS 接口地址，或本机 HTTP 回环地址。");
        if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("请填写模型名称。");
        if (token.Any(char.IsControl)) throw new ArgumentException("密钥包含无效字符。");
        return new(uri, model.Trim(), token.Trim());
    }
}

internal static class ChatClient
{
    private static readonly HttpClient Client = new(new HttpClientHandler {
        AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = Timeout.InfiniteTimeSpan };

    // Encode long data URLs in bounded segments so the JSON writer does not
    // reserve worst-case escape space for a whole multi-megabyte string.
    [JsonConverter(typeof(TileConverter))]
    private sealed record Tile(ChatPng Png);

    private sealed class TileConverter : JsonConverter<Tile>
    {
        public override Tile Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, Tile value, JsonSerializerOptions options)
        {
            // Only the last block can have padding. Keep the prefix and encoded
            // blocks on the same UTF-16 writer overload for a single JSON value.
            writer.WriteStringValueSegment(ChatImage.Prefix, false);
            const int block = 3 * 1024;
            Span<char> encoded = stackalloc char[4 * 1024];
            int left = value.Png.Length;
            foreach (var bytes in value.Png.Blocks)
            {
                var remaining = bytes.AsSpan();
                while (!remaining.IsEmpty)
                {
                    int length = Math.Min(remaining.Length, block);
                    if (!Convert.TryToBase64Chars(remaining[..length], encoded, out int written))
                        throw new InvalidDataException("图片编码失败。");
                    remaining = remaining[length..];
                    left -= length;
                    writer.WriteStringValueSegment(encoded[..written], left == 0);
                }
            }
        }
    }

    internal static object User(string text, IReadOnlyList<ChatImage> images)
    {
        if (images.Count == 0) return new { role = "user", content = text };
        var parts = new List<object> { new { type = "text", text } };
        for (int i = 0; i < images.Count; i++)
        {
            var image = images[i];
            if (image.Tiles.Count > 1)
            {
                string order = image.Vertical ? "从上到下" : "从左到右";
                parts.Add(new { type = "text", text = $"第 {i+1} 张图分成 {image.Tiles.Count} 个相邻重叠片段，请{order}阅读。" });
            }
            foreach (var png in image.Tiles)
                parts.Add(new { type = "image_url", image_url = new { url = new Tile(png) } });
        }
        return new { role = "user", content = parts };
    }

    private const string Interrupted = "回答传输中断，请重试。";
    private const int ResponseLimit = 4 * 1024 * 1024;
    private const string TooLarge = "服务响应超过 4 MB。";

    // Count raw response bytes before decoding UTF-8. Checking decoded text or
    // each SSE record alone would miss a large stream or an unterminated line.
    private sealed class ResponseBody(Stream source) : Stream
    {
        private int remaining = ResponseLimit;
        private int Consume(int count)
        {
            if ((remaining -= count) < 0) throw new InvalidDataException(TooLarge);
            return count;
        }
        public override int Read(byte[] buffer, int offset, int count) =>
            Consume(source.Read(buffer, offset, Math.Min(count, remaining + 1)));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            Consume(await source.ReadAsync(buffer[..Math.Min(buffer.Length, remaining + 1)], token).ConfigureAwait(false));
        public override bool CanRead => true;
        public override bool CanWrite => false;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static async ValueTask<string?> ReadStreamLine(StreamReader reader, CancellationToken cancel)
    {
        try { return await reader.ReadLineAsync(cancel).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            cancel.ThrowIfCancellationRequested();
            throw new InvalidDataException(Interrupted, ex);
        }
    }

    private static JsonDocument ParseEvent(string payload, bool atEnd)
    {
        try { return JsonDocument.Parse(payload); }
        catch (JsonException ex)
        {
            throw new InvalidDataException(atEnd ? Interrupted : "回答格式异常，请检查模型服务。", ex);
        }
    }

    internal static async Task<string> Complete(ChatConnection connection, object[] messages, int characters,
        IProgress<string> progress, CancellationToken cancel, Action<string>? trace = null, HttpClient? transport = null)
    {
        // The caller supplies a snapshot. Large inline images can take a whole
        // UI frame to serialize before the first network await.
        var submission = new { model = connection.Model, messages, stream = true };
        using var request = new HttpRequestMessage(HttpMethod.Post, connection.Address);
        trace?.Invoke("serialize");
        request.Content = await Task.Run(() =>
        {
            if (characters >= 64 * 1024)
            {
                var content = new SegmentedJson(cancel);
                using var json = new Utf8JsonWriter(content);
                JsonSerializer.Serialize(json, submission);
                json.Flush();
                return (HttpContent)content;
            }
            var payload = new ArrayBufferWriter<byte>();
            using var writer = new Utf8JsonWriter(payload);
            JsonSerializer.Serialize(writer, submission);
            writer.Flush();
            return new ReadOnlyMemoryContent(payload.WrittenMemory);
        }, cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        if (connection.Token.Length > 0)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", connection.Token);
        trace?.Invoke("send");
        using var response = await (transport ?? Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel)
            .ConfigureAwait(false);
        // The response points back to its request. Once the upload is done,
        // detach its serialized copy while the model streams the answer.
        // Retries serialize the queued images again.
        request.Content.Dispose();
        request.Content = null;
        trace?.Invoke("headers");
        if (!response.IsSuccessStatusCode)
            throw new InvalidDataException($"模型服务返回 HTTP {(int)response.StatusCode}，请检查连接和权限。");
        if (response.Content.Headers.ContentLength > ResponseLimit) throw new InvalidDataException(TooLarge);
        using var source = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var body = new ResponseBody(source);
        var answer = new StringBuilder();
        if (string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = new StreamReader(body, Encoding.UTF8);
            bool finished = false;
            var data = new StringBuilder();
            while (true)
            {
                string? line = await ReadStreamLine(reader, cancel).ConfigureAwait(false);
                if (line is { Length: > 0 })
                {
                    if (line.StartsWith("data:", StringComparison.Ordinal))
                        data.AppendLine(line[5..].TrimStart());
                    continue;
                }
                if (data.Length > 0)
                {
                    string payload = data.ToString().Trim();
                    data.Clear();
                    if (payload == "[DONE]") { finished = true; break; }
                    using var part = ParseEvent(payload, line == null);
                    var root = part.RootElement;
                    if (root.TryGetProperty("error", out _)) throw new InvalidDataException("模型服务返回错误。");
                    var choices = root.GetProperty("choices");
                    if (choices.GetArrayLength() > 0)
                    {
                        var first = choices[0];
                        if (first.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object &&
                            delta.TryGetProperty("content", out var content) && content.GetString() is { } text)
                        {
                            if (answer.Length == 0) trace?.Invoke("delta");
                            answer.Append(text);
                            progress.Report(text);
                        }
                        if (first.TryGetProperty("finish_reason", out var reason) &&
                            reason.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(reason.GetString()))
                            finished = true;
                    }
                }
                if (line == null) break;
            }
            if (!finished) throw new InvalidDataException(Interrupted);
        }
        else
        {
            try
            {
                using var doc = await JsonDocument.ParseAsync(body, cancellationToken: cancel).ConfigureAwait(false);
                answer.Append(doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString());
            }
            catch (Exception error) when (error is IOException or HttpRequestException)
            {
                cancel.ThrowIfCancellationRequested();
                throw new InvalidDataException(Interrupted, error);
            }
            catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
            {
                throw new InvalidDataException("回答格式异常，请检查模型服务。", error);
            }
        }
        cancel.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(answer.ToString())) throw new InvalidDataException("模型没有返回可显示的回答。");
        trace?.Invoke("complete");
        return answer.ToString();
    }
}
