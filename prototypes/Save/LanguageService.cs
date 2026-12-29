using System.Globalization;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

// Secrets stay in memory unless the user explicitly saves one provider in the
// system vault. Profiles and exported choices never contain a destination.
internal sealed record LanguageService(bool Custom = false, int Language = 0, string AppId = "",
    string YoudaoKey = "", string Address = "", string Model = "", string Token = "")
{
    // Shared by default, but tied to this service instance in offline fixtures.
    internal HttpClient? Transport { get; init; }

    internal static readonly string[] Names = ["简体中文", "繁體中文", "英语", "日语", "韩语", "法语", "德语", "西班牙语", "俄语"];
    private static readonly string[] Codes = ["zh-CHS", "zh-CHT", "en", "ja", "ko", "fr", "de", "es", "ru"];
    internal string LanguageCode => Codes[Language];
    internal LanguageService WithLanguage(string code)
    {
        int index = Array.IndexOf(Codes, code.Trim());
        return index < 0 ? throw new InvalidDataException("不支持该翻译语言。") : this with { Language = index };
    }
    // Only UI choices are serialized. An imported file never supplies a new
    // network address, user ID or credentials to an existing connection.
    internal sealed record Choices(bool Custom, int Language);
    internal const string ChoicesFile = "translation-choices.json";
    internal Choices Options => new(Custom, Language);

    internal static LanguageService LoadChoices(string folder)
    {
        try
        {
            var file = new FileInfo(Path.Combine(folder, ChoicesFile));
            if (file.LinkTarget != null) throw new IOException("翻译偏好不能是链接。");
            using var input = file.OpenRead();
            if (input.Length > 1024) throw new IOException("翻译偏好文件过大。");
            var choices = JsonSerializer.Deserialize<Choices>(input) ?? throw new InvalidDataException("翻译偏好为空。");
            var result = new LanguageService(choices.Custom, choices.Language);
            result.Validate();
            return result;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        var legacy = LegacyPreferences.Load(folder);
        return new LanguageService(legacy.Value("CustomTranslation") is "true" or "1")
            .WithLanguage(legacy.Value("YoudaoLanguage") ?? Codes[0]);
    }

    internal static LanguageService Current { get; set; } = new();
    // Called only by an explicit translation action. Starting FlyPin, loading
    // preferences and opening the workbench never open a credential store.
    internal static async Task<LanguageService> ForRequest()
    {
        var service=Current;
        if (service.Ready || (service.Custom ? service.Address.Length+service.Model.Length+service.Token.Length
            : service.AppId.Length+service.YoudaoKey.Length)!=0) return service;
        string profile=Portable.Data;
        var stored=await Task.Run(()=>QuestionVault.ReadTranslation(profile,service));
        if (!ReferenceEquals(Current,service) || profile!=Portable.Data)
            throw new IOException("翻译设置已变化，请重新选择翻译。");
        return Current=stored;
    }
    internal static ChatConnection? Vision { get; set; }
    internal bool Ready => Custom ? Address.Length > 0 && Model.Length > 0 : AppId.Length > 0 && YoudaoKey.Length > 0;
    public override string ToString() => Custom ? "自定义视觉接口" : "有道图片翻译";

    internal void Validate()
    {
        if (Language < 0 || Language >= Names.Length) throw new InvalidDataException("请选择默认目标语言。");
        if (Custom && (Address != "" || Model != "" || Token != "")) _ = ChatConnection.Create(Address, Model, Token);
        if (!Custom && (AppId.Length == 0) != (YoudaoKey.Length == 0))
            throw new InvalidDataException("请同时填写有道 App ID 和应用密钥。");
    }

    internal static SKBitmap Sample()
    {
        var sample = new SKBitmap(410, 100);
        using var canvas = new SKCanvas(sample);
        using var font = new SKFont(SKTypeface.Default, 34);
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        canvas.Clear(SKColors.White);
        canvas.DrawText("FLYPIN 8246", 14, 62, SKTextAlign.Left, font, paint);
        return sample;
    }

    internal async Task<string> Translate(SKBitmap image, CancellationToken token)
    {
        Validate();
        if (!Ready) throw new InvalidOperationException("请在「视觉识别」中配置截图翻译。");
        if (!Custom) return (await RequestYoudao(image, token)).Text;
        var target = ChatConnection.Create(Address, Model, Token);
        var picture = await Task.Run(() => ChatImage.Encode(image), token);
        var prompt = "识别图中可读文字，按原阅读顺序翻译成" + Names[Language] + "。只返回译文，保留有意义的分段。";
        var answer = await ChatClient.Complete(target, [ChatClient.User(prompt, [picture])],
            prompt.Length + picture.EncodedLength, new Progress<string>(), token, transport: Transport);
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(answer)) throw new InvalidDataException("没有识别到可翻译的文字。");
        return answer.Trim();
    }

    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(45) };

    internal sealed record TranslationOutput(string Text, (PixelBox Bounds, string Text)[] Blocks);

    internal async Task<TranslationOutput> WithOverlay(SKBitmap image, CancellationToken token)
    {
        // The classic custom service promises plain text, not a geometry
        // schema. Structured model overlays remain a separate extraction mode.
        if (Custom) return new(await Translate(image, token), []);
        Validate();
        if (!Ready) throw new InvalidOperationException("请在「视觉识别」中配置截图翻译。");
        return await RequestYoudao(image, token);
    }

    private async Task<TranslationOutput> RequestYoudao(SKBitmap image, CancellationToken token)
    {
        var frame = await Task.Run(() => ChatImage.Encode(image, singleFrame: true).Tiles.Single(), token);
        var bytes = frame.Blocks.SelectMany(b => b).ToArray();
        int width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16));
        int height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20));
        string encoded = Convert.ToBase64String(bytes);
        token.ThrowIfCancellationRequested();
        string salt = Guid.NewGuid().ToString("N");
        string time = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        string input = encoded.Length <= 20 ? encoded : encoded[..10] + encoded.Length.ToString(CultureInfo.InvariantCulture) + encoded[^10..];
        string signature = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(AppId + input + salt + time + YoudaoKey)));
        using var content = new FormUrlEncodedContent(new Dictionary<string,string>
        {
            ["q"] = encoded, ["type"] = "1", ["from"] = "auto", ["to"] = Codes[Language], ["appKey"] = AppId,
            ["salt"] = salt, ["curtime"] = time, ["signType"] = "v3", ["sign"] = signature, ["docType"] = "json", ["render"] = "0"
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://openapi.youdao.com/ocrtransapi/v2") { Content = content };
        using var response = await (Transport ?? Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode) throw new IOException("有道图片翻译返回 HTTP " + (int)response.StatusCode + "。");
        await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, token);
        return ParseYoudao(await response.Content.ReadAsStringAsync(token), image.Width, image.Height, width, height);
    }

    internal static TranslationOutput ParseYoudao(string response, int width, int height, int encodedWidth, int encodedHeight)
    {
        using var document = JsonDocument.Parse(response);
        var root = document.RootElement;
        if (!root.TryGetProperty("errorCode", out var value) ||
            !int.TryParse(value.ToString(), CultureInfo.InvariantCulture, out var code))
            throw new InvalidDataException("有道未返回有效的图片翻译结果。");
        if (code != 0) throw new IOException($"有道图片翻译失败，错误码 {code}。请核对应用密钥和图片翻译权限。");
        if (!root.TryGetProperty("resRegions", out var regions) || regions.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("没有找到可翻译的文字。");
        var text = string.Join(Environment.NewLine, regions.EnumerateArray()
            .Where(v => v.ValueKind == JsonValueKind.Object && v.TryGetProperty("tranContent", out var t) && t.ValueKind == JsonValueKind.String)
            .Select(v => v.GetProperty("tranContent").GetString()?.Trim()).Where(s => !string.IsNullOrEmpty(s)));
        if (text.Length == 0) throw new InvalidDataException("有道未在图中返回可翻译的文字。");
        var blocks = new List<(PixelBox Bounds, string Text)>();
        if (root.TryGetProperty("orientation", out var orientation) && orientation.ToString() is not ("" or "Up") ||
            root.TryGetProperty("textAngle", out var tilt) &&
            double.TryParse(tilt.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double angle) && Math.Abs(angle) >= 1)
            return new(text, []);
        foreach (var region in regions.EnumerateArray())
        {
            if (region.ValueKind != JsonValueKind.Object || !region.TryGetProperty("tranContent", out var part) ||
                part.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(part.GetString()) ||
                !region.TryGetProperty("boundingBox", out var box)) continue;
            string[] xy = box.ToString().Split(',');
            if (xy.Length != 4 || !int.TryParse(xy[0], out int x) || !int.TryParse(xy[1], out int y) ||
                !int.TryParse(xy[2], out int w) || !int.TryParse(xy[3], out int h) || w <= 0 || h <= 0) continue;
            // Enclose the source region after scaling, including partial edge pixels.
            double X(long value) => Math.Clamp(value * (double)width / encodedWidth, 0, width);
            double Y(long value) => Math.Clamp(value * (double)height / encodedHeight, 0, height);
            int left = (int)X(x), top = (int)Y(y);
            var area = new PixelBox(left, top, (int)Math.Ceiling(X((long)x + w)) - left,
                (int)Math.Ceiling(Y((long)y + h)) - top);
            if (area.Width >= 8 && area.Height >= 8) blocks.Add((area, part.GetString()!.Trim()));
        }
        return new(text, [.. blocks]);
    }
}
