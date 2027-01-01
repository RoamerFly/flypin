using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using System.Linq;
using System.Collections.Generic;

static class UpdatePreferencesSmoke
{
    static readonly BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
    static void Require(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
    }

    static void Locked(string path, Action save)
    {
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { save(); }
            catch (TargetInvocationException ex)
            {
                if (ex.InnerException is IOException || ex.InnerException is UnauthorizedAccessException) return;
                throw;
            }
            throw new Exception("Unexpected write to " + path);
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        try { Test(args[0], args.Length==2 && args[1]=="--dialog"); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    static IEnumerable<Control> Controls(Control root)
    {
        foreach (Control item in root.Controls)
        {
            yield return item;
            foreach (var child in Controls(item)) yield return child;
        }
    }

    static void CheckDialog(Assembly exe, Func<object> read, string xml)
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        var window = exe.GetType("SettingsWindow", true);
        foreach (string button in new[] { "取消", "应用设置", "应用设置" })
        {
            var prefs = read();
            bool before = (bool)prefs.GetType().GetField("CheckUpdatesOnStartup").GetValue(prefs);
            Console.WriteLine("Checking " + button);
            using (var form = (Form)Activator.CreateInstance(window, prefs, false))
            {
                form.Show();
                Application.DoEvents();
                var toggle = Controls(form).OfType<CheckBox>().Single(c=>c.AccessibleName=="启动时检查更新");
                Require(toggle.Visible && toggle.Enabled && toggle.Checked==before, "loaded switch");
                typeof(CheckBox).GetMethod("OnClick", Members).Invoke(toggle, new object[]{EventArgs.Empty});
                var draft = window.GetField("Draft", Members).GetValue(form);
                Require((bool)prefs.GetType().GetField("CheckUpdatesOnStartup").GetValue(draft)!=before, "draft");
                Controls(form).OfType<Button>().Single(b=>b.Text==button).PerformClick();
                bool apply = button=="应用设置";
                Require(form.DialogResult==(apply ? DialogResult.OK : DialogResult.Cancel), "button result");
                if (apply) prefs.GetType().GetMethod("WriteSettings", Members).Invoke(draft,new object[]{xml,prefs});
                form.Close();
                Require((bool)prefs.GetType().GetField("CheckUpdatesOnStartup").GetValue(read())==(before^apply), "reopen");
            }
        }
        Console.WriteLine("PASS private Windows desktop settings switch, cancel, apply and reopen");
    }

    static void Test(string app, bool dialog)
    {
        var exe = Assembly.LoadFrom(Path.Combine(app, "FlyPin.exe"));
        var type = exe.GetType("Preferences", true);
        var load = type.GetMethod("LoadUpdatePreferences", Members);
        var write = type.GetMethod("WriteSettings", Members);
        var skip = type.GetMethod("SkipUpdate", Members);
        var enabled = type.GetField("CheckUpdatesOnStartup");
        var ignored = type.GetField("SkippedUpdateVersion");
        var data = Path.Combine(app, "env", "data");
        var xml = Path.Combine(data, "settings.xml");
        var startup = Path.Combine(data, "update-startup.txt");
        var skipped = Path.Combine(data, "update-skip.txt");
        Directory.CreateDirectory(data);
        foreach (string path in new[] { xml, startup, skipped })
            Require(!File.Exists(path) && !Directory.Exists(path), "Expected a clean test installation");
        Func<object> read = () => {
            object result = type.GetMethod("Read").Invoke(null, new object[] {xml});
            load.Invoke(result, new object[] {data});
            return result;
        };
        const string original = "<Preferences><CheckUpdatesOnStartup>false</CheckUpdatesOnStartup>" +
            "<SkippedUpdateVersion>1.0.2</SkippedUpdateVersion><SaveFolder>测试 路径</SaveFolder></Preferences>";
        File.WriteAllText(xml, original);
        var prefs = read();
        Require(!(bool)enabled.GetValue(prefs) && (string)ignored.GetValue(prefs)=="1.0.2", "legacy");
        skip.Invoke(prefs, new object[] {data, "1.0.3", false});
        Require((string)ignored.GetValue(read())=="1.0.3" && !File.Exists(skipped), "XML skip");
        skip.Invoke(prefs, new object[] {data, "1.0.4", true});
        File.WriteAllText(startup, "1");
        prefs = read();
        Require((bool)enabled.GetValue(prefs) && (string)ignored.GetValue(prefs)=="1.0.4", "local overrides");
        Console.WriteLine("PASS XML and managed preferences after reload");
        var changed = type.GetMethod("Copy").Invoke(prefs, null);
        enabled.SetValue(changed, false);
        type.GetField("SaveFolder").SetValue(changed,"新 测试路径");
        Action save = () => write.Invoke(changed, new object[] {xml, prefs});
        string before = Convert.ToBase64String(File.ReadAllBytes(xml));
        Locked(startup, save);
        Require(Convert.ToBase64String(File.ReadAllBytes(xml))==before &&
            File.ReadAllText(startup)=="1", "XML rollback");
        Locked(xml, save);
        Require(File.ReadAllText(startup)=="1", "early preference change");
        save();
        Require(!(bool)enabled.GetValue(read()) && File.ReadAllText(startup)=="0", "disable");
        Locked(skipped, () => skip.Invoke(changed, new object[] {data, "1.0.5", false}));
        Require((string)ignored.GetValue(changed)=="1.0.4" && File.ReadAllText(skipped)=="1.0.4", "failed skip");
        skip.Invoke(changed, new object[] {data, "1.0.5", false});
        Require((string)ignored.GetValue(read())=="1.0.5", "skip override");
        Require(Directory.GetFiles(data,"*.tmp").Length==0 && Directory.GetFiles(data,"*.bak").Length==0, "residue");
        Console.WriteLine("PASS locked XML, startup and skip rollback, retry and clean directory");
        File.WriteAllText(startup, "bad");
        File.WriteAllText(skipped, "bad");
        File.WriteAllText(xml, original.Replace("false","true"));
        Require(!(bool)enabled.GetValue(read()), "bad startup");
        File.WriteAllText(startup, "0");
        var last = read();
        Require(!(bool)enabled.GetValue(last) && (string)ignored.GetValue(last)=="1.0.2", "skip fallback");
        File.WriteAllText(skipped, "1.0.6");
        Require((string)ignored.GetValue(read())=="1.0.6", "final skip");
        Console.WriteLine("PASS malformed switch paused checks and malformed skip fell back to XML");
        if (dialog) CheckDialog(exe, read, xml);
    }
}
