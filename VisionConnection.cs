using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

// Both connection dialogs use the same model list and image round trip.
internal sealed class VisionConnection : Panel
{
    sealed class Preset
    {
        internal readonly string Name, Endpoint;
        internal readonly string[] Models;
        internal Preset(string name, string endpoint, params string[] models)
        {
            Name=name;
            Endpoint=endpoint;
            Models=models;
        }
    }
    static readonly Preset[] presets={
        new Preset("DeepSeek","https://api.deepseek.com/chat/completions","deepseek-flash"),
        new Preset("智谱 GLM","https://open.bigmodel.cn/api/paas/v4/chat/completions",
            "glm-4.6v-flash","glm-4.6v-flashx","glm-4.6v"),
        new Preset("OpenAI","https://api.openai.com/v1/chat/completions","gpt-5.4-mini","gpt-5.4-nano"),
        new Preset("自定义接口（兼容 OpenAI）",null)
    };

    readonly JadeSelect provider;
    readonly TextBox address, engine, pass;
    readonly Panel addressRow, modelRow, keyRow;
    readonly SoftButton probe;
    readonly Label hint;
    JadeSelect models;
    bool changing;
    CancellationTokenSource checking;

    internal event Action Changed;
    Preset Service { get { return presets[provider.SelectedIndex]; } }
    internal string Endpoint { get { return Service.Endpoint ?? address.Text.Trim(); } }
    internal string Model { get { return models==null ? engine.Text.Trim() : models.Text; } }
    internal string Key { get { return pass.Text.Trim(); } }

    public VisionConnection(string endpoint,string model,string key)
    {
        Name="visionConnection";
        BackColor=Aurora.Panel;
        ForeColor=Aurora.Light;
        Padding=new Padding(12,6,12,6);
        Width=480;
        Height=268;
        int index=Array.FindIndex(presets,p=>p.Endpoint==endpoint && Array.IndexOf(p.Models,model)>=0);
        // Only the untouched local placeholder may show a suggested cloud provider.
        if (endpoint==new Preferences().VisionEndpoint && string.IsNullOrEmpty(model) && string.IsNullOrEmpty(key))
            index=0;
        provider=new JadeSelect(Array.ConvertAll(presets,p=>p.Name)) {
            Name="visionProvider",AccessibleName="模型服务",SelectedIndex=index<0 ? presets.Length-1 : index };
        address=new TextBox { Name="endpoint",AccessibleName="视觉接口完整地址",
            Text=index<0 ? endpoint : new Preferences().VisionEndpoint };
        engine=new TextBox { Name="model",AccessibleName="视觉模型名",Text=index<0 ? model : "" };
        pass=new TextBox { Name="key",AccessibleName="视觉 API Key",UseSystemPasswordChar=true,Text=key };
        AddRow("模型服务",provider,0);
        addressRow=AddRow("完整接口地址",new JadeField(address),1);
        modelRow=AddRow("视觉模型",new JadeField(engine),2);
        keyRow=AddRow("API Key",new JadeField(pass),3);
        probe=new SoftButton { Name="verifyVision",Text="验证连接",AccessibleName="验证视觉连接",
            Width=118,Dock=DockStyle.Right };
        hint=new Label { ForeColor=Aurora.Muted,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft };
        var foot=new Panel { Height=42, Dock=DockStyle.Bottom, Padding=new Padding(4,2,4,2) };
        foot.Controls.Add(hint);
        foot.Controls.Add(probe);
        Controls.Add(foot);
        ConfigureModel(model);
        provider.SelectedIndexChanged+=(s,e)=>{
            changing=true;
            try { pass.Clear(); ConfigureModel(null); }
            finally { changing=false; }
            Notify();
        };
        address.TextChanged+=(s,e)=>{ pass.Clear(); Notify(); };
        engine.TextChanged+=(s,e)=>Notify();
        pass.TextChanged+=(s,e)=>Notify();
        probe.Click+=(s,e)=>Verify();
        Disposed+=(s,e)=>{ if(checking!=null) checking.Cancel(); };
        ResetProbe();
    }

    Panel AddRow(string caption,Control field,int index)
    {
        var row=new Panel { Left=12, Top=6+52*index, Width=Width-24, Height=50,
            Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right, Padding=new Padding(4,5,4,5) };
        var label=new Label { Text=caption,TextAlign=ContentAlignment.MiddleLeft,Width=114,Dock=DockStyle.Left };
        field.Dock=DockStyle.Fill;
        row.Controls.Add(field);
        row.Controls.Add(label);
        Controls.Add(row);
        return row;
    }

    void ConfigureModel(string current)
    {
        if(models!=null) { models.Dispose(); models=null; }
        bool custom=Service.Endpoint==null;
        addressRow.Visible=custom;
        engine.Parent.Visible=custom;
        if(!custom)
        {
            models=new JadeSelect(Service.Models) { Name="visionModels", AccessibleName="视觉模型",
                Dock=DockStyle.Fill,SelectedIndex=Math.Max(0,Array.IndexOf(Service.Models,current)) };
            models.SelectedIndexChanged+=(s,e)=>Notify();
            modelRow.Controls.Add(models);
            models.BringToFront();
        }
        int top=custom ? 110 : 58;
        modelRow.Top=top;
        keyRow.Top=top+52;
        Height=top+106+52;
    }

    void ResetProbe()
    {
        probe.Text="验证连接";
        probe.Enabled=true;
        hint.Text="验证只发送内置测试图。";
    }
    void Notify()
    {
        if(changing) return;
        if(checking!=null) checking.Cancel();
        ResetProbe();
        if(Changed!=null) Changed();
    }
    internal static bool NeedsConnection(string endpoint,string model,string key)
    {
        return string.IsNullOrWhiteSpace(model) ||
            (string.IsNullOrWhiteSpace(key) && Array.Exists(presets,p=>p.Endpoint!=null && endpoint==p.Endpoint));
    }
    internal void ValidateInput()
    {
        Vision.Address(Endpoint);
        if(Model.Length==0) throw new ArgumentException("请填写支持图片输入的模型 ID。");
        if(Service.Endpoint!=null && Key.Length==0) throw new ArgumentException("请填写 "+Service.Name+" 的 API Key。");
    }
    async void Verify()
    {
        using(var cancel=new CancellationTokenSource())
        {
            checking=cancel;
            probe.Enabled=false;
            probe.Text="验证中…";
            hint.Text="正在检查图片识别能力…";
            try
            {
                ValidateInput();
                using(var sample=new Bitmap(410,100))
                {
                    using(var g=Graphics.FromImage(sample))
                    using(var font=new Font("Arial",25,FontStyle.Bold))
                    {
                        g.Clear(Color.White);
                        g.DrawString("FLYPIN 8246",font,Brushes.Black,14,18);
                    }
                    var reply=await Vision.Request(sample,Endpoint,Model,Key,
                        "Read the exact text in the supplied image. Return only the text.",cancel.Token);
                    if(cancel.IsCancellationRequested || IsDisposed) return;
                    if(!reply.Contains("FLYPIN 8246")) throw new InvalidOperationException("已连接，但模型未正确读出测试图中的文字。");
                    probe.Text="验证通过";
                    hint.Text="已连接，图片识别正常。";
                }
            }
            catch(Exception ex)
            {
                if(cancel.IsCancellationRequested || IsDisposed) return;
                probe.Text="重新验证";
                hint.Text="验证失败，请检查连接。";
                JadeDialog.Show(FindForm(),ex.Message,"验证视觉连接");
            }
            finally
            {
                if(checking==cancel)
                {
                    checking=null;
                    if(!IsDisposed) probe.Enabled=true;
                }
            }
        }
    }
}
