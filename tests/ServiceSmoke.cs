using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static partial class PinSmoke
{

    static void InstallYoudaoFixture()
    {
        var prefs = Field(app, "prefs");
        var type = prefs.GetType();
        type.GetField("YoudaoAppId").SetValue(prefs, "flypin-youdao-fixture");
        Call(prefs,"SaveYoudaoKey","masked-test-password");
        var port = File.ReadAllText(Path.Combine(output,"port.txt")).Trim();
        var address = new Uri("http://127.0.0.1:" + port + "/ocrtransapi/v2");
        var service = app.GetType().Assembly.GetType("YoudaoTranslation").GetMethod("Request",
            BindingFlags.NonPublic | BindingFlags.Static);
        Func<Bitmap,string,string,string,CancellationToken,Task<string>> send = (image,id,key,language,cancel) =>
            (Task<string>)service.Invoke(null,new object[]{address,image,id,key,language,cancel});
        app.GetType().GetField("TranslationRequest",Members).SetValue(app,send);
    }

    static void ServiceSettingsCheck()
    {
        Action<Form> show = f => Children(f).OfType<Button>().Single(b=>b.Text=="视觉识别").PerformClick();
        Func<Form,string,TextBox> field = (f,label) => Children(f).OfType<TextBox>().Single(b=>b.AccessibleName==label);
        OnLayoutWindow(f=>f.GetType().Name=="SettingsWindow",f=>{
            show(f);
            Children(f).OfType<Button>().Single(b=>b.Text=="使用 DeepSeek").PerformClick();
            var vision = field(f,"视觉 API Key");
            var youdao = field(f,"有道应用密钥");
            Check(vision.UseSystemPasswordChar && youdao.UseSystemPasswordChar,"service passwords in clear");
            vision.Text="masked-test-vision";
            field(f,"有道 App ID").Text="flypin-youdao-fixture";
            youdao.Text="masked-test-password";
            Children(f).OfType<Button>().Single(b=>b.Text=="应用设置").PerformClick();
        });
        Call(app,"Settings");
        var path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"env/data/settings.xml");
        Check(!File.ReadAllText(path).Contains("masked-test-"),"plaintext in settings");
        var type=Field(app,"prefs").GetType();
        var loaded=type.GetMethod("Read").Invoke(null,new object[]{path});
        Check((string)Call(loaded,"VisionKey")=="masked-test-vision","DeepSeek key reload");
        Check((string)Call(loaded,"YoudaoKey")=="masked-test-password","Youdao key reload");
        var publicCopy=Call(loaded,"ForExport");
        Check((string)type.GetField("ProtectedVisionKey").GetValue(publicCopy)=="" &&
              (string)type.GetField("ProtectedYoudaoKey").GetValue(publicCopy)=="","credentials in portable settings export");
        type.GetField("VisionEndpoint").SetValue(loaded,"https://other.example.com/chat/completions");
        type.GetField("YoudaoAppId").SetValue(loaded,"wrong-app-id");
        Check((string)Call(loaded,"VisionKey")=="" && (string)Call(loaded,"YoudaoKey")=="","key no longer bound to endpoint/app");
        OnLayoutWindow(f=>f.GetType().Name=="SettingsWindow",f=>{
            show(f);
            WindowImage(f,"service-settings.png");
            Check(field(f,"有道 App ID").Text=="flypin-youdao-fixture","reopened ID");
            field(f,"视觉 API Key").Clear();
            field(f,"有道应用密钥").Clear();
            Children(f).OfType<Button>().Single(b=>b.Text=="取消").PerformClick();
        });
        Call(app,"Settings");
        Check((string)Call(Field(app,"prefs"),"VisionKey")=="masked-test-vision","cancel changed persisted key");
        File.WriteAllText(Path.Combine(output,"services.txt"),"PASS: visible service settings, masked distinct keys, DPAPI reload, endpoint/app binding, export clears both encrypted keys, cancellation preserves settings.");
    }
}
