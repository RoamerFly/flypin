using System.Security.Cryptography;
using System.Text.Json;

namespace FlyPin.Desktop;

// Authorizations are local to a profile and provider. The profile only holds
// a revocable reference. Neither exports nor migrations carry that reference.
internal static partial class QuestionVault
{
#if CLASSIC_NATIVE
    internal static Func<string,byte[]?,bool,byte[]?>? TranslationStoreForTest;
#endif
    private static byte[]? TranslationStore(string directory,bool custom,byte[]? value,bool remove)
    {
        string account=Scope(directory,custom ? "Translation/Custom" : "Translation/Youdao");
#if CLASSIC_NATIVE
        var storage=TranslationStoreForTest ?? throw new IOException("需要隔离的翻译凭据替身。");
        return storage(account,value,remove);
#else
        return Access(account,value,remove);
#endif
    }

    internal static string TranslationRef(bool custom) => custom ? "translation-custom.ref" : "translation-youdao.ref";

    private static string? Reference(string directory,bool custom)
    {
        var file=new FileInfo(Path.Combine(directory,TranslationRef(custom)));
        if (file.LinkTarget!=null || file.Exists && (file.Length>32 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            throw new IOException("本机翻译连接记录异常，请重新保存。");
        if (!file.Exists || file.Length==0) return null;
        string value=File.ReadAllText(file.FullName);
        if (!Guid.TryParseExact(value,"N",out _)) throw new IOException("本机翻译连接记录异常，请重新保存。");
        return value;
    }

    internal static void SaveTranslation(string directory,LanguageService service,string id)
    {
        if (id.Length==0) { TranslationStore(directory,service.Custom,null,true); return; }
        service.Validate();
        if (!service.Ready) throw new IOException("请先填写当前翻译服务的连接。");
        byte[] bytes=service.Custom
            ? JsonSerializer.SerializeToUtf8Bytes(new { id,service.Address,service.Model,service.Token })
            : JsonSerializer.SerializeToUtf8Bytes(new { id,service.AppId,service.YoudaoKey });
        try
        {
            if (bytes.Length>Limit) throw new IOException("翻译连接超过凭据库限制。");
            TranslationStore(directory,service.Custom,bytes,false);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static LanguageService ReadTranslation(string directory,LanguageService service)
    {
        var id=Reference(directory,service.Custom);
        if (id==null) return service;
        var bytes=TranslationStore(directory,service.Custom,null,false);
        if (bytes==null) return service;
        try
        {
            if (bytes.Length is 0 or > Limit) throw new InvalidDataException();
            using var json=JsonDocument.Parse(bytes);
            string Value(string name)=>json.RootElement.GetProperty(name).GetString() ?? throw new InvalidDataException();
            if (Value("id")!=id) throw new InvalidDataException();
            var result=service.Custom
                ? service with {Address=Value("Address"),Model=Value("Model"),Token=Value("Token")}
                : service with {AppId=Value("AppId"),YoudaoKey=Value("YoudaoKey")};
            result.Validate();
            if (!result.Ready) throw new InvalidDataException();
            return result;
        }
        catch (Exception) { throw new IOException("保存的翻译连接无法读取，请在「视觉识别」中重新配置。"); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
