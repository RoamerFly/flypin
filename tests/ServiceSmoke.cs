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
        app.GetType().GetField("TranslationEndpoint",Members).SetValue(app,address);
    }

    static void ServiceSettingsCheck()
    {
        Action<Form> show = f => Children(f).OfType<Button>().Single(b=>b.Text=="视觉识别").PerformClick();
        Func<Form,string,TextBox> field = (f,label) => Children(f).OfType<TextBox>().Single(b=>b.AccessibleName==label);
        OnLayoutWindow(f=>f.GetType().Name=="SettingsWindow",f=>{
            show(f);
            var provider=f.Controls.Find("visionProvider",true).Single();
            var service=provider.GetType().GetProperty("SelectedIndex");
            Check(provider.Text=="DeepSeek" && f.Controls.Find("visionModels",true).Single().Text=="deepseek-flash","fresh preset");
            field(f,"视觉 API Key").Text="mock-provider-secret";
            service.SetValue(provider,1,null);
            Check(field(f,"视觉 API Key").Text=="" && f.Controls.Find("visionModels",true).Single().Text=="glm-4.6v-flash","key isolation");
            service.SetValue(provider,2,null);
            var model=f.Controls.Find("visionModels",true).Single();
            service.SetValue(model,1,null);
            Check(model.Text=="gpt-5.4-nano","OpenAI model choice");
            service.SetValue(provider,3,null);
            Check(field(f,"视觉接口完整地址").Visible && field(f,"视觉模型名").Visible,"custom address");
            field(f,"视觉 API Key").Text="mock-local-secret";
            field(f,"视觉接口完整地址").Text="https://example.com/chat/completions";
            Check(field(f,"视觉 API Key").Text=="","custom endpoint key isolation");
            service.SetValue(provider,0,null);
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
        Call(app,"ShowChatWindow");
        var chat=(Form)Field(app,"chat");
        foreach(bool remember in new[]{false,true})
        {
            OnLayoutWindow(f=>f.Text=="问答模型连接",f=>{
                var provider=f.Controls.Find("visionProvider",true).Single();
                var select=provider.GetType().GetProperty("SelectedIndex");
                if(!remember)
                {
                    Check(provider.Text=="DeepSeek" && field(f,"视觉 API Key").Text=="masked-test-vision","settings not shown in chat");
                    select.SetValue(provider,2,null);
                    Check(field(f,"视觉 API Key").Text=="","provider carried over key");
                    select.SetValue(f.Controls.Find("visionModels",true).Single(),1,null);
                    field(f,"视觉 API Key").Text="masked-test-chat";
                }
                Check(provider.Text=="OpenAI" && f.Controls.Find("visionModels",true).Single().Text=="gpt-5.4-nano","chat provider selection");
                var box=(CheckBox)f.Controls.Find("rememberVision",true).Single();
                Check(!box.Checked,"temporary by default");
                box.Checked=remember;
                ((Button)f.AcceptButton).PerformClick();
            });
            ((Button)chat.Controls.Find("connection",true).Single()).PerformClick();
            var stored=type.GetMethod("Read").Invoke(null,new object[]{path});
            Check((string)Call(stored,"VisionKey")==(remember ? "masked-test-chat" : "masked-test-vision"),"chat save mode");
            Check((string)Field(stored,"VisionModel")==(remember ? "gpt-5.4-nano" : "deepseek-flash"),"chat model persistence");
            Check((string)Call(stored,"YoudaoKey")=="masked-test-password" && !File.ReadAllText(path).Contains("masked-test-"),"key leak");
        }
        chat.Close();
        File.WriteAllText(Path.Combine(output,"services.txt"),"PASS: provider and model choices, temporary and saved chat, visible service settings, masked distinct keys, DPAPI reload, endpoint/app binding, export clears both encrypted keys, cancellation preserves settings.");
    }
}
