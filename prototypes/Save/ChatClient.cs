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
            foreach (var url in image.Tiles)
                parts.Add(new { type = "image_url", image_url = new { url } });
        }
        return new { role = "user", content = parts };
    }

    internal static async Task<string> Complete(ChatConnection connection, object[] messages,
        IProgress<string> progress, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, connection.Address) {
            Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new { model = connection.Model, messages, stream = true }))
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        if (connection.Token.Length > 0)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", connection.Token);
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidDataException($"模型服务返回 HTTP {(int)response.StatusCode}，请检查连接和权限。");
        using var body = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        var answer = new StringBuilder();
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            using var reader = new StreamReader(body, Encoding.UTF8);
            bool finished = false;
            var data = new StringBuilder();
            while (true)
            {
                string? line = await reader.ReadLineAsync(cancel).ConfigureAwait(false);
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
                    using var part = JsonDocument.Parse(payload);
                    var root = part.RootElement;
                    if (root.TryGetProperty("error", out _)) throw new InvalidDataException("模型服务返回错误。");
                    var choices = root.GetProperty("choices");
                    if (choices.GetArrayLength() > 0)
                    {
                        var first = choices[0];
                        if (first.TryGetProperty("delta", out var delta) &&
                            delta.TryGetProperty("content", out var content) && content.GetString() is { } text)
                        {
                            answer.Append(text);
                            progress.Report(text);
                        }
                        if (first.TryGetProperty("finish_reason", out var reason) &&
                            reason.ValueKind == JsonValueKind.String) finished = true;
                    }
                }
                if (line == null) break;
            }
            if (!finished) throw new InvalidDataException("回答传输中断，请重试。");
        }
        else
        {
            using var doc = await JsonDocument.ParseAsync(body, cancellationToken: cancel).ConfigureAwait(false);
            answer.Append(doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString());
        }
        if (string.IsNullOrWhiteSpace(answer.ToString())) throw new InvalidDataException("模型没有返回可显示的回答。");
        return answer.ToString();
    }
}
