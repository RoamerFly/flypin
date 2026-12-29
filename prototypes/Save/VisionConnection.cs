using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

// Both 1.0.1 entry points use this same editor. Initialising the suggested
// provider does not opt a blank settings draft into any service.
internal sealed class VisionConnection : Border
{
    private const string LocalAddress = "http://127.0.0.1:1234/v1/chat/completions";
    private readonly SaveWindow? host;
    private readonly ComboBox provider = new() { Name="visionProvider",
        ItemsSource=QuestionModel.Presets.Select(p=>p.Name).ToArray() };
    private readonly ComboBox models = new() { Name="visionModels" };
    private readonly TextBox address = new() { Name="endpoint", MaxLength=4096, PlaceholderText="https://…/v1/chat/completions" };
    private readonly TextBox customModel = new() { Name="model", MaxLength=512 };
    private readonly TextBox secret = new() { Name="key", PasswordChar='●', MaxLength=4096 };
    private readonly Button verify = new() { Name="verifyVision", Width=118, Height=38,
        HorizontalContentAlignment=HorizontalAlignment.Center, VerticalContentAlignment=VerticalAlignment.Center };
    private readonly TextBlock hint = new() { Name="visionStatus", TextWrapping=TextWrapping.Wrap,
        VerticalAlignment=VerticalAlignment.Center };
    private readonly Grid addressRow, modelRow, customRow;
    private CancellationTokenSource? checking;
    private bool changing;
    internal event Action? Changed;
    internal TextBlock Hint => hint;
    internal void FocusService() => provider.Focus();

#if CLASSIC_NATIVE
    internal HttpClient? ProbeTransport { get; set; }
#endif

    internal VisionConnection(SaveWindow? host,string endpoint,string model,string key)
    {
        this.host=host;
        Name="visionConnection";
        Padding=new Thickness(16,6);
        Bind(BackgroundProperty,this.GetResourceObservable("FlyPinPanel"));
        hint.Bind(TextBlock.ForegroundProperty,hint.GetResourceObservable("FlyPinMuted"));
        AutomationProperties.SetName(verify,"验证视觉连接");
        var foot = new Grid { ColumnDefinitions=new("*,118"), ColumnSpacing=6, Height=42, Margin=new(0,4,0,0) };
        Grid.SetColumn(verify,1);
        foot.Children.Add(hint);
        foot.Children.Add(verify);
        static Grid Field(string name,Control field)
        {
            var row = new Grid { ColumnDefinitions=new("114,*"), Height=52 };
            row.Children.Add(new TextBlock { Text=name, VerticalAlignment=VerticalAlignment.Center });
            field.HorizontalAlignment=HorizontalAlignment.Stretch;
            field.VerticalAlignment=VerticalAlignment.Center;
            field.Height=40;
            AutomationProperties.SetName(field,name);
            Grid.SetColumn(field,1);
            row.Children.Add(field);
            return row;
        }
        addressRow=Field("完整接口地址",address);
        modelRow=Field("视觉模型",models);
        customRow=Field("视觉模型",customModel);
        Child=new StackPanel { Children={
            Field("模型服务",provider),addressRow,modelRow,customRow,Field("API Key",secret),foot } };
        Load(endpoint,model,key);
        provider.SelectionChanged+=(_,_) =>
        {
            if (changing || provider.SelectedIndex<0) return;
            changing=true;
            try { secret.Clear(); ConfigureModel(""); }
            finally { changing=false; }
            Notify();
        };
        address.TextChanging+=(_,_) =>
        {
            if (changing) return;
            changing=true;
            try { secret.Clear(); }
            finally { changing=false; }
            Notify();
        };
        models.SelectionChanged+=(_,_)=>Notify();
        customModel.TextChanging+=(_,_)=>Notify();
        secret.TextChanging+=(_,_)=>Notify();
        verify.Click+=Verify;
        DetachedFromVisualTree+=(_,_)=>ResetProbe();
    }

    private QuestionModel Service => QuestionModel.Presets[provider.SelectedIndex];
    internal string Endpoint => Service.Endpoint ?? address.Text?.Trim() ?? "";
    internal string Model => Service.Endpoint==null ? customModel.Text?.Trim() ?? "" : models.SelectedItem as string ?? "";
    internal string Key => secret.Text?.Trim() ?? "";

    internal ChatConnection Current()
    {
        if (Model.Length==0) throw new ArgumentException("请填写支持图片输入的模型 ID。");
        if (Service.Endpoint!=null && Key.Length==0)
            throw new ArgumentException($"请填写 {Service.Name} 的 API Key。");
        return ChatConnection.Create(Endpoint,Model,Key);
    }

    internal void Load(string endpoint,string model,string key)
    {
        bool untouched=(endpoint.Length==0 || endpoint==LocalAddress) && model.Length==0 && key.Length==0;
        int index=untouched ? 0 : endpoint.Length==0 && key.Length==0 ? QuestionModel.Find(model) :
            Uri.TryCreate(endpoint,UriKind.Absolute,out var url) ? QuestionModel.Find(model,url) : QuestionModel.Presets.Length-1;
        changing=true;
        try
        {
            provider.SelectedIndex=index;
            bool custom=Service.Endpoint==null;
            address.Text=custom && endpoint.Length>0 ? endpoint : LocalAddress;
            customModel.Text=custom ? model : "";
            ConfigureModel(model);
            secret.Text=key;
        }
        finally { changing=false; }
        ResetProbe();
    }

    private void ConfigureModel(string selected)
    {
        bool custom=Service.Endpoint==null;
        Height=custom ? 268 : 216;
        addressRow.IsVisible=customRow.IsVisible=custom;
        modelRow.IsVisible=!custom;
        models.ItemsSource=Service.Models;
        models.SelectedIndex=custom ? -1 : Math.Max(0,Array.IndexOf(Service.Models,selected));
    }

    private void Notify()
    {
        if (changing) return;
        ResetProbe();
        Changed?.Invoke();
    }

    internal void ResetProbe()
    {
        var previous=checking;
        checking=null;
        previous?.Cancel();
        verify.Content="验证连接";
        verify.IsEnabled=true;
        hint.Text="验证只发送内置测试图。";
    }

    private async void Verify(object? sender,RoutedEventArgs args)
    {
        if (checking!=null || TopLevel.GetTopLevel(this) is not Window owner || !owner.IsVisible) return;
        using var request=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        checking=request;
        verify.IsEnabled=false;
        verify.Content="验证中…";
        hint.Text="正在检查图片识别能力…";
        try
        {
            HttpClient? transport=null;
#if CLASSIC_NATIVE
            transport=ProbeTransport ?? throw new IOException("需要离线验证替身。");
#endif
            await QuestionWindow.VerifyVision(Current(),request.Token,transport);
            if (checking!=request || !owner.IsVisible) return;
            verify.Content="验证通过";
            hint.Text="已连接，图片识别正常。";
        }
        catch (Exception error)
        {
            if (checking!=request || !owner.IsVisible) return;
            verify.Content="重新验证";
            hint.Text="验证失败，请检查连接。";
            string message=error switch
            {
                ArgumentException or InvalidDataException => error.Message,
                OperationCanceledException => "验证超时，请重试。",
                _ => "无法连接模型服务，请检查接口地址和网络后重试。"
            };
            try { await Failure(owner,message); }
            catch (Exception) { if (checking==request) hint.Text=message; }
        }
        finally
        {
            if (checking==request) { checking=null; verify.IsEnabled=true; }
        }
    }

    private async Task Failure(Window owner,string message)
    {
        var alert=new Window { Title="验证视觉连接", Width=400, SizeToContent=SizeToContent.Height,
            WindowStartupLocation=WindowStartupLocation.CenterOwner, CanResize=false, Topmost=owner.Topmost };
        var ok=new Button { Content="确定", Width=92, Height=34, IsDefault=true, IsCancel=true,
            HorizontalAlignment=HorizontalAlignment.Right, Classes={ "accent" } };
        ok.Click+=(_,_)=>alert.Close(true);
        alert.Content=new StackPanel { Margin=new(18), Spacing=16, Children={
            new TextBlock { Text=message, TextWrapping=TextWrapping.Wrap },ok } };
        DesktopTheme.StyleDialog(alert);
        if (host!=null) await host.ShowSettingsDialog(alert,owner);
        else await alert.ShowDialog(owner);
    }
}
