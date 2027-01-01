using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Core;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // A persisted Windows preference is distinct from a usable system capability.
    internal Task VerifyLinuxPrivacy(bool legacy,CancellationToken token) =>
        VerifyUnavailablePrivacy(legacy,token,AppContext.BaseDirectory,Path.Combine(AppContext.BaseDirectory,"env","data"),_=>"ready");

    internal async Task VerifyUnavailablePrivacy(bool legacy,CancellationToken token,string root,string data,
        Func<Window,string> describe)
    {
        if (Portable.Data!=data || DesktopWindowPrivacy.Supported ||
            DesktopWindowPrivacy.Initialize(Portable.Data)!=null)
            throw new IOException("Expected private profile and unsupported capture exclusion");
        const string reason="当前系统不支持此窗口选项。演示时可以只共享选定的窗口或浏览器标签页。";
        void State()
        {
            if (DesktopWindowPrivacy.State()!=(false,reason) ||
                DesktopWindowPrivacy.Preference.Read(Portable.Data)!=legacy ||
                File.Exists(Path.Combine(Portable.Data,ProfilePreferences.DisplayPrivacyFile)))
                throw new IOException("Runtime privacy state or stored preference changed");
        }
        async Task Frame(string phase,Window window)
        {
            await Task.Delay(550,token);
            string path=Path.Combine(root,(legacy ? "legacy-" : "empty-")+phase);
            File.WriteAllText(path+".tmp",describe(window));
            File.Move(path+".tmp",path+".ready");
            while (!File.Exists(path+".done")) await Task.Delay(40,token);
        }
        void Refused(Window window)
        {
            foreach (var value in new[]{true,false})
            {
                try { DesktopWindowPrivacy.Set(window,value); throw new IOException("Unexpected privacy change"); }
                catch (PlatformNotSupportedException) { }
                State();
            }
        }
        State();
        bool wayland=Environment.GetEnvironmentVariable("XDG_SESSION_TYPE")=="wayland";
        Show();
        while (!IsVisible || ClientSize.Width<=0 || wayland && !IsActive) await Task.Delay(40,token);
        Activate();
        Refused(this);
        await Frame("main",this);
        foreach (bool apply in new[]{false,true})
        {
            var view=new ClassicPreferences();
            new PreferenceEditor(this,view).Open("系统");
            var result=ShowSettingsDialog(view,this);
            while (!view.IsVisible || view.Body.Viewport.Height<=100 || view.ApplyButton.Bounds.Width<=0 ||
                wayland && !view.IsActive)
                await Task.Delay(40,token);
            view.Activate();
            var toggle=view.Rows.GetVisualDescendants().OfType<ToggleButton>().Single(t=>
                AutomationProperties.GetName(t)=="录制隐形");
            var hint=view.Rows.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Text==reason);
            if (!IsVisible || !toggle.IsEffectivelyVisible || toggle.IsEffectivelyEnabled || toggle.IsChecked!=false ||
                !hint.IsEffectivelyVisible || hint.Bounds.Height<=0 || AutomationProperties.GetHelpText(toggle)!=reason)
                throw new IOException("Unavailable switch, visible explanation or accessibility hint differs");
            Refused(view);
            if (!apply) await Frame("settings",view);
            var finish=apply ? view.ApplyButton : view.DismissButton;
            if (!finish.IsEffectivelyEnabled) throw new IOException("Settings action disabled");
            finish.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (await result.WaitAsync(token)!=apply) throw new IOException("Wrong settings result");
            State();
            await Task.Delay(250,token);
        }
    }
}
