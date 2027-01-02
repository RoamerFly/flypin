using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Wayland can supply a clean screenshot without a share. Opting into a
    // switchable pointer for this run must never travel in exported profiles.
    private bool allowStillPointer;
    private bool allowScrollMask;

    private sealed partial class PreferenceEditor
    {
        private bool stillPointer;
        private bool scrollMask;
        private static readonly string[] Sections =
            ["系统", "外观", "截图", "贴图", "保存", "标注", "快捷键与动作", "内置快捷键", "鼠标", "视觉识别", "导入与导出", "关于"];
        private string page = Sections[0];
        private bool busy;
        private string? pendingColor;
        private ToggleButton? globalSwitch, fullscreenSwitch;

        private void ApplyTrayShortcut(bool pause)
        {
            if (busy || !view.IsVisible || !view.IsEnabled || HasCaptureChild(view)) return;
            if (host.waylandShortcutsReady && !pause)
            {
                _ = host.ChangeTrayPortalKeys(false,view);
                return;
            }
            host.ToggleTrayShortcuts(pause);
            if (pause)
            {
                original.Pause = draft.Pause = host.PauseFullscreen.IsChecked == true;
                if (fullscreenSwitch != null) fullscreenSwitch.IsChecked = draft.Pause;
            }
            else
            {
                original.Global = draft.Global = host.GlobalF1.IsChecked == true;
                if (globalSwitch != null) globalSwitch.IsChecked = draft.Global;
            }
        }

        internal void Open(string? initial = null)
        {
            OpenDraft(ReadPreferences(), initial);
        }

        private void OpenDraft(PreferenceDraft preferences, string? initial)
        {
            original = preferences;
            stillPointer = host.allowStillPointer;
            scrollMask = host.allowScrollMask;
            draft = original.Copy();
            foreach (string name in Sections)
            {
                var item = new Button { Content = name, Classes = { "navigation" } };
                item.Click += (_, _) =>
                {
                    item.Focus();
                    Display(name);
                };
                view.Navigation.Children.Add(item);
            }
            view.Opened += (_, _) =>
            {
                host.editTrayShortcut = ApplyTrayShortcut;
                if (host.waylandShortcutsReady)
                {
                    host.PortalKeysChanged += RefreshPortalSwitch;
                    RefreshPortalSwitch();
                }
                var selected = view.Navigation.Children.OfType<Button>().FirstOrDefault(b => Equals(b.Content,page));
                selected?.Focus();
                selected?.BringIntoView();
            };
            view.Closed += (_, _) =>
            {
                if (host.editTrayShortcut == ApplyTrayShortcut) host.editTrayShortcut = null;
                host.PortalKeysChanged -= RefreshPortalSwitch;
            };
            view.DismissButton.Click += (_, _) => view.Close(false);
            view.Closing += (_, e) => { if (busy) e.Cancel = true; };
            view.ApplyButton.Click += async (_, _) => await Apply();
            view.ResetButton.Click += async (_, _) => await Run(async () =>
            {
                if (!await host.ConfirmPreference(view, "恢复默认", "恢复 FlyPin 的默认偏好？点击应用设置后生效。", "恢复默认")) return;
                // A reset changes preferences, not authorization. Retain only
                // the original service accounts, never half-edited endpoints.
                draft = new PreferenceDraft
                {
                    PortablePrivacy = original.PortablePrivacy,
                    Translation = original.Translation with { Custom = false, Language = 0 },
                    VisionAddress = original.VisionAddress,
                    VisionKey = original.VisionKey,
                    Model = original.VisionAddress.Length == 0 ? "" : original.Model,
                    Instructions = "回答我截图中的问题，给出答案和简要理由。"
                };
                if (host.waylandShortcutsReady) draft.Global = original.Global;
                stillPointer = false;
                scrollMask = false;
                loadedFromXml = false;
                pendingColor = null;
                Display(page);
            });
            Display(initial ?? page);
            if (warnings.Count > 0) Feedback(string.Join("\n", warnings));
        }

        private void Feedback(string message)
        {
            view.Feedback.Text = message;
            ToolTip.SetTip(view.Feedback, string.IsNullOrEmpty(message) ? null : message);
        }

        private async Task Run(Func<Task> work)
        {
            if (busy) return;
            busy = true;
            try { Feedback(""); await work(); }
            catch (Exception e) { Feedback(e.Message); }
            finally { busy = false; }
        }

        private async Task Apply()
        {
            bool done = false;
            await Run(async () =>
            {
                if (pendingColor != null) throw new InvalidDataException("请在标注页输入六位颜色，如 #D84A2F。");
                draft.Validate();
                // The default quick-save folder is resolved when saving. A
                // desktop folder need not exist to restore that default.
                if (draft.Quick != original.Quick && !string.IsNullOrWhiteSpace(draft.Quick.Folder) &&
                    File.Exists(draft.Quick.DirectoryPath()))
                    throw new IOException("快速保存目录指向文件，请重新选择。");
                if (original.Pins.RestoreSession && !draft.Pins.RestoreSession &&
                    !await host.ConfirmStopPinRecovery(view)) return;
                if (loadedFromXml && draft.Archive.Enabled && original.Archive != draft.Archive &&
                    !await host.ConfirmPreference(view, "确认自动保存", "导入的配置会将截图自动保存到以下目录。请核对路径。\n" +
                        draft.Archive.Output().DirectoryPath(), "继续")) return;
                if (draft.Archive.Enabled && draft.Archive.KeepDays > 0 && original.Archive != draft.Archive &&
                    !await host.ConfirmPreference(view, "自动清理", "自动留存将清理超过 " + draft.Archive.KeepDays +
                        " 天的留存文件。请核对目录。\n" + draft.Archive.Output().DirectoryPath(), "应用")) return;
                bool changeGrant = host.waylandShortcutsReady && (original.Global != draft.Global ||
                    draft.Global && !original.Keys.SequenceEqual(draft.Keys));
                bool enable = draft.Global;
                if (changeGrant)
                {
                    if (host.PortalKeysBusy) throw new InvalidOperationException("请先完成或取消当前的系统快捷键申请。");
                    if (enable && !await host.ConfirmPreference(view,"申请系统快捷键",
                        (host.PortalKeysActive ? "将结束原快捷键会话，重新申请。取消系统授权后原按键将停用。\n" : "") +
                        "保存设置后，FlyPin 会请桌面系统为本次运行分配全局快捷键。具体按键以系统授权为准，不会更改启动时申请的设置。",
                        "保存并申请")) return;
                }
                if (host.closed || !view.IsVisible) return;
                var content = (Control)view.Content!;
                content.IsEnabled = false;
                try
                {
                    await Commit();
                    if (changeGrant && !host.closed && view.IsVisible)
                    {
                        await host.SetPortalKeys(view,enable);
                        RefreshPortalSwitch();
                        if (host.PortalKeysActive != enable)
                        {
                            Feedback("其他设置已保存。" + host.portalNotice);
                            return;
                        }
                    }
                    host.allowStillPointer = stillPointer;
                    host.allowScrollMask = scrollMask;
                    done = true;
                }
                finally { content.IsEnabled = true; }
            });
            if (done) view.Close(true);
        }

        private void Display(string section)
        {
            page = section;
            view.Heading.Text = section;
            foreach (Button button in view.Navigation.Children)
                button.Classes.Set("selected", Equals(button.Content, section));
            globalSwitch = fullscreenSwitch = null;
            view.Rows.Children.Clear();
            view.Body.Offset = default;
            Feedback("");
            switch (section)
            {
                case "系统":
                    Group("启动与窗口");
                    Switch("关闭主窗口时收至托盘", draft.Tray, b => draft.Tray = b);
                    Switch("录制隐形", draft.Privacy, b => draft.Privacy = b, unavailable["privacy"]);
                    if (DesktopWindowPrivacy.Supported) Info("默认关闭。开启后，截图、录屏和屏幕共享可能看不到 FlyPin 窗口、错误弹窗和标注。点击应用设置后生效。");
                    else if (draft.PortablePrivacy is bool privacy && (privacy || privacy != original.PortablePrivacy))
                        Info($"配置中的录制隐形偏好为「{(privacy ? "开启" : "关闭")}」。本机仅保留偏好，截图、录屏和屏幕共享仍可能显示 FlyPin 窗口。");
                    Switch(OperatingSystem.IsWindows() ? "登录 Windows 后启动" : "登录后启动 FlyPin",
                        draft.Login, b => draft.Login = b, unavailable["login"]);
                    if (unavailable["login"] != null)
                        ActionRow("处理启动项冲突或移动程序后", "重新检查", () =>
                        {
                            RefreshStartup(LoginStartup.Read);
                            return Task.CompletedTask;
                        });
                    Switch("启动时检查更新", draft.Updates, b => draft.Updates = b,
                        StartupOffersAvailable ? null : "当前启动方式不支持自动检查更新。", compactReason:true);
                    Switch(OperatingSystem.IsWindows() ? "在资源管理器右键菜单中显示 FlyPin" :
                        OperatingSystem.IsLinux() ? "图片打开方式中显示「FlyPin · 置顶图片」" : "接受 Finder 置顶图片服务（菜单由系统管理）",
                        draft.FileMenu, b => draft.FileMenu = b, unavailable["menu"]);
                    Group("全局快捷键");
                    ShortcutSwitches();
                    Group("剪贴板");
                    Select("复制图文反馈时", ["图片和文字", "仅图片", "仅文字"], draft.Look.FeedbackFormat,
                        i => draft.Look = draft.Look with { FeedbackFormat = i });
                    Group("打开方式");
                    Switch("在截图记录和视频的打开方式中显示 FlyPin",
                        draft.Documents, b => draft.Documents = b, unavailable["documents"]);
                    Switch("用普通打开方式打开图片时也直接贴图", draft.OpenPins, b => draft.OpenPins = b);
                    break;
                case "外观":
                    Select("界面主题", ["跟随系统", "浅色", "深色"], draft.Theme, i => draft.Theme = i);
                    Switch("按钮悬停动画", draft.Look.Animations, b => draft.Look = draft.Look with { Animations = b });
                    Switch("编辑画布显示极光背景", draft.Look.EditorSky, b => draft.Look = draft.Look with { EditorSky = b });
                    break;
                case "截图": CapturePage(); break;
                case "贴图":
                    Number("置顶贴图不透明度（%）", draft.Pins.PinOpacity, 20, 100, n => draft.Pins = draft.Pins with { PinOpacity = n });
                    Switch("下次启动时恢复贴图与分组", draft.Pins.RestoreSession, b => draft.Pins = draft.Pins with { RestoreSession = b });
                    Switch("关闭贴图前询问", draft.Pins.ConfirmPinClose, b => draft.Pins = draft.Pins with { ConfirmPinClose = b });
                    break;
                case "保存": SavingPage(); break;
                case "标注": AnnotationPage(); break;
                case "快捷键与动作":
                    ShortcutSwitches();
                    foreach (int i in new[] { 0, 2, 5, 1, 3, 4 })
                        Field(i == 3 ? "恢复上次贴图" : ShortcutProfile.Labels[i], draft.Keys[i],
                            v => draft.Keys[i] = v.Trim(), 64).Classes.Add("shortcut");
                    Info(host.waylandShortcutsReady
                        ? "组合键用于窗口内操作，也作为系统申请时的建议。留空可解除窗口内绑定，系统按键请在授权时选择。"
                        : "输入 F1、Ctrl+2 等组合，留空可解除绑定。");
                    ActionRow("在系统中绑定截图、贴图等操作", DesktopCapture.UsesPortal ? "系统快捷键" : "快捷键命令",
                        () => host.ShowShortcutCommands(view));
                    break;
                case "内置快捷键":
                    Group("工作台");
                    string mod = OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";
                    Info($"{mod}+C   复制截图\n{mod}+S   保存图片\n{mod}+Shift+S   快速保存");
                    Info($"{mod}+Z   撤销标注　{mod}+Y   重做　{mod}+Shift+Z   清空标注\nDelete   删除选中标注　Esc   取消选择或正在绘制的折线");
                    Info($"{mod}+P   打印　{mod}+Shift+P   打印预览 / 分页 PDF");
                    Group("截图选区");
                    Info($"按住 Alt 显示辅助线，{CaptureGuideSettings.SnapShortcut}。\nShift+C 识字，{mod}+T 贴图，{mod}+P 打印。\nL 长截图，G 打开录屏选项。");
                    break;
                case "鼠标":
                    Group("截图选区");
                    string[] choices = ["无动作", "复制截图", "置顶贴图", "另存为…", "识字", "快速保存", "取消截图"];
                    Select("左键双击", choices, (int)draft.Mouse.DoubleClick,
                        i => draft.Mouse = draft.Mouse with { DoubleClick = (SelectionMouseAction)i });
                    Select("中键单击", choices, (int)draft.Mouse.MiddleClick,
                        i => draft.Mouse = draft.Mouse with { MiddleClick = (SelectionMouseAction)i });
                    Group("贴图");
                    Switch("双击关闭贴图", draft.Pins.DoubleClickCloses, b => draft.Pins = draft.Pins with { DoubleClickCloses = b });
                    Info("中键切换原始大小与之前的视图，Shift + 滚轮可在缩略图内浏览。");
                    break;
                case "视觉识别":
                    Services();
                    break;
                case "导入与导出":
                    ActionRow("保存当前草稿", "导出配置…", async () => Feedback(await ExportSettings(view, ExportDraft())));
                    ActionRow("打开 FlyPin 设置文件", "导入配置…", ImportDraft);
                    Info("配置包含快捷键、标注、外观和快速保存路径。导入后点击「应用设置」生效。配置不包含密钥、问答内容和历史。");
                    Group("本机资料");
                    ActionRow(Data, "打开数据目录", async () =>
                    {
                        Directory.CreateDirectory(Data);
                        using var item = await view.StorageProvider.TryGetFolderFromPathAsync(new Uri(Path.GetFullPath(Data)));
                        if (item == null || !await view.Launcher.LaunchFileAsync(item)) throw new IOException("无法打开数据目录。");
                    });
                    ActionRow("单独管理资料迁移、待办和撤销", "管理导入", () => host.ImportProfile(view));
                    break;
                case "关于":
                    string platform = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";
                    string arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
                    Group("FlyPin  " + typeof(SaveWindow).Assembly.GetName().Version?.ToString(3) + "  ·  " + platform + " " + arch);
                    Info("截图、置顶和复拍对照。开发者 RoamerFly");
                    var check = new Button { Content = "检查更新…", Classes = { "primary" } };
                    check.Click += async (_, _) =>
                    {
                        string? version = null;
                        await Run(async () => version = await host.ShowClassicUpdate(view));
                        if (version == null || !view.IsVisible || host.closed) return;
                        await Apply();
                        if (view.IsVisible || host.closed) return;
                        // Wait for the settings modal owner to be restored before
                        // asking the host to prepare its second confirmation.
                        await Task.Yield();
                        host.CheckPortableUpdate(false, version);
                    };
                    Row("版本更新", check);
                    Link("开发者", "RoamerFly", DeveloperHome);
                    Link("项目主页", "在 GitHub 打开", ProjectHome);
                    Link("问题反馈", "查看与提交问题", ProjectHome + "/issues");
                    Group("帮助与维护");
                    Link("使用手册", "查看操作说明", ProjectHome + "/blob/main/manual/usage.md");
                    ActionRow("检查本地签名清单和完整包", "离线更新", () => host.ShowOfflinePackage(view));
                    ActionRow("录屏、音频与文字识别组件", "检查与修复", () => host.ShowRuntimeRepair(view));
                    if (PortableLaunch.Managed)
                    {
                        var rollback = new Button { Content = "回退到旧版…" };
                        rollback.Click += async (_, _) =>
                        {
                            bool proceed = false;
                            await Run(async () => proceed = await host.ConfirmPreference(view,"回退到旧版",
                                "继续将关闭设置并放弃未应用的更改。核对旧版备份后，还需要确认才能重启回退。","继续"));
                            if (!proceed || !view.IsVisible || host.closed) return;
                            view.Close(false);
                            await Task.Yield();
                            if (!view.IsVisible && !host.closed) host.CheckPortableUpdate(true);
                        };
                        Row("检查本地旧版备份",rollback);
                    }
                    break;
            }
        }

        private void RefreshStartup(Func<(bool Enabled, string? Unavailable)> read)
        {
            var state = read();
            unavailable["login"] = state.Unavailable;
            // The integration was disabled while unavailable. Adopt the actual
            // external value without treating it as a requested registration.
            if (state.Unavailable == null) original.Login = draft.Login = state.Enabled;
            Display(page);
        }

        private void RefreshPortalSwitch()
        {
            if (globalSwitch != null) globalSwitch.IsEnabled = !host.PortalKeysBusy;
            if (fullscreenSwitch != null)
            {
                bool pause=host.PauseFullscreen.IsChecked==true;
                if (fullscreenSwitch.IsEnabled!=host.CanPausePortal)
                {
                    original.Pause=draft.Pause=pause;
                    Display(page);
                }
            }
            // Rebase only actual grant changes, never discard an uncommitted
            // choice because the compositor updated a shortcut description.
            if (host.PortalKeysBusy || original.Global == host.PortalKeysActive) return;
            original.Global = draft.Global = host.PortalKeysActive;
            if (globalSwitch != null) globalSwitch.IsChecked = draft.Global;
        }

        private void ShortcutSwitches()
        {
            if (host.waylandShortcutsReady)
            {
                globalSwitch = Switch("启用全局快捷键",draft.Global,b => draft.Global = b);
                globalSwitch.IsEnabled = !host.PortalKeysBusy;
                Info("仅限本次运行。应用设置后向系统申请或停用快捷键，启动时是否申请可在「系统快捷键」中设置。");
                fullscreenSwitch = Switch(page == "快捷键与动作" ? "全屏应用前台时暂停快捷键" : "全屏应用前台时暂停",
                    draft.Pause,b=>draft.Pause=b,host.CanPausePortal ? null :
                    "当前桌面未提供全屏状态。GNOME 可选用 FlyPin 附件，或在托盘中手动停用快捷键。");
                return;
            }
            string? reason = host.GlobalF1.IsVisible ? null : "当前桌面请通过系统快捷键绑定命令。";
            globalSwitch = Switch("启用全局快捷键", draft.Global, b => draft.Global = b, reason);
            fullscreenSwitch = Switch(page == "快捷键与动作" ? "全屏应用前台时暂停快捷键" : "全屏应用前台时暂停", draft.Pause, b => draft.Pause = b, reason);
        }

        private void CapturePage()
        {
            Select("选区工具栏样式", ["图标模式", "文本按钮模式"], draft.Toolbar.TextButtons ? 1 : 0,
                i => draft.Toolbar = draft.Toolbar with { TextButtons = i == 1 });
            ActionRow("工具栏按钮", "编辑按钮…", async () =>
            {
                await host.ConfigureRegionToolbar(view, draft.Toolbar, next => draft.Toolbar = next);
                Display(page);
            });
            Switch(CaptureGuideSettings.SnapPreference, draft.Guides.CaptureDetectElements, b => draft.Guides = draft.Guides with { CaptureDetectElements = b });
            Switch("截图默认包含鼠标指针", draft.Toolbar.IncludeCursor, b => draft.Toolbar = draft.Toolbar with { IncludeCursor = b });
            if (DesktopCapture.UsesPortal && PortalMonitor.SupportsStill)
            {
                Switch("允许在选区切换指针（本次运行）", stillPointer, b => stillPointer = b);
                Info("单屏时开启上面任一选项会请求共享显示器，取得首帧即结束共享。仅开启第二项时，截图默认不带指针，可按反引号切换。桌面不支持时沿用系统截图。");
            }
            Switch("多层截图包含鼠标指针", draft.Guides.NestedCaptureCursor, b => draft.Guides = draft.Guides with { NestedCaptureCursor = b });
            Switch("识字后直接复制", draft.OcrCopy, b => draft.OcrCopy = b);
            Number("历史截图数量（0 关闭）", draft.History, 0, 99999, n => draft.History = n);
            Number("历史选区数量（0 关闭）", draft.Regions, 0, 99999, n => draft.Regions = n);
            DecimalRow("默认延时（秒）", draft.Plan.Seconds, 0, 60, n => draft.Plan = draft.Plan with { Seconds = n });
            Info("托盘的「自定义 / 延时截图」可临时调整倒计时，并选择固定尺寸。");
            Info("降低上限后，较早的记录可能在后续清理时移除。");
            Group("选区辅助线");
            Select("显示辅助线", ["按住 Alt 显示", "始终显示", "关闭"], draft.Guides.GuideMode, i => draft.Guides = draft.Guides with { GuideMode = i });
            Switch("光标十字线", draft.Guides.GuideCursor, b => draft.Guides = draft.Guides with { GuideCursor = b });
            Switch("选区中心线", draft.Guides.GuideCenter, b => draft.Guides = draft.Guides with { GuideCenter = b });
            Switch("选区边缘延长线", draft.Guides.GuideEdges, b => draft.Guides = draft.Guides with { GuideEdges = b });
            Switch("三分构图网格", draft.Guides.GuideThirds, b => draft.Guides = draft.Guides with { GuideThirds = b });
            Switch("光标放大镜", draft.Guides.GuideMagnifier, b => draft.Guides = draft.Guides with { GuideMagnifier = b });
            Number("放大倍数", draft.Guides.MagnifierZoom, 1, 100, n => draft.Guides = draft.Guides with { MagnifierZoom = n });
            Group("长截图");
            Select("默认拼接方向", ["垂直", "水平"], draft.Scroll.LongHorizontal ? 1 : 0, i => draft.Scroll = draft.Scroll with { LongHorizontal = i == 1 });
            Switch("反向滚动时裁去末端", draft.Scroll.LongTrimReverse, b => draft.Scroll = draft.Scroll with { LongTrimReverse = b });
            Switch("长图保留一个鼠标指针", draft.Scroll.LongIncludeCursor, b => draft.Scroll = draft.Scroll with { LongIncludeCursor = b });
            Switch("长截图控制窗启用快捷键", draft.Scroll.LongShortcuts, b => draft.Scroll = draft.Scroll with { LongShortcuts = b });
            if (DesktopCapture.UsesPortal && PinInput.IsGnomeWayland(host))
            {
                Switch("共享显示器并显示长图遮罩（本次运行）", scrollMask, b => scrollMask = b);
                Info("需要 FlyPin 的 GNOME 扩展，共享屏需为 100% 缩放，各屏布局不能重叠。其他屏使用不同缩放时需第 19 版或更高的扩展。长截图时需授权共享整个显示器，选区外变暗，可在选区内手动滚动。关闭后恢复原有方式。");
            }
            Group("框选完成后");
            Switch("松开鼠标后显示选区工具栏", draft.ToolbarOnRelease, b => draft.ToolbarOnRelease = b);
            Info("默认松开鼠标后保留选区与工具栏，可原位标注和编辑。选择保存时再打开保存窗口。");
        }

        private void AnnotationPage()
        {
            var swatch = new Border { CornerRadius = new(8), Width = 32, Height = 32,
                Background = new SolidColorBrush(Color.FromUInt32(unchecked((uint)draft.Look.InkArgb))) };
            var field = new TextBox { Width = 150, MaxLength = 7,
                Text = pendingColor ?? $"#{draft.Look.InkArgb & 0xffffff:X6}" };
            AutomationProperties.SetName(field, "标注颜色");
            SaveWindow.ConfigureEditor(field);
            field.TextChanged += (_, _) =>
            {
                string raw = field.Text?.Trim() ?? "";
                string hex = raw.StartsWith('#') ? raw[1..] : raw;
                if (hex.Length == 6 && Color.TryParse("#" + hex, out var color))
                {
                    draft.Look = draft.Look with { InkArgb = unchecked((int)color.ToUInt32()) };
                    swatch.Background = new SolidColorBrush(color);
                    pendingColor = null;
                    Feedback("");
                }
                else
                {
                    pendingColor = raw;
                    Feedback("请输入六位颜色，如 #D84A2F。");
                }
            };
            var choose = ClassicButton("", () => _ = Run(async () =>
            {
                var picked = await host.PickAnnotationColor(view, Color.FromUInt32(unchecked((uint)draft.Look.InkArgb)));
                if (picked is not { } color || !view.IsVisible) return;
                draft.Look = draft.Look with { InkArgb = unchecked((int)color.ToUInt32()) };
                pendingColor = null;
                field.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
                swatch.Background = new SolidColorBrush(color);
            }));
            choose.Name = "pickAnnotationColor";
            choose.Content = swatch;
            choose.Padding = new(3);
            AutomationProperties.SetName(choose,"选择标注颜色");
            ToolTip.SetTip(choose,"选择标注颜色");
            Row("标注颜色", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { choose, field } });
            Number("箭头线宽（像素）", draft.Look.ArrowWidth, 1, 48, n => draft.Look = draft.Look with { ArrowWidth = n });
            Number("矩形线宽（像素）", draft.Look.BoxWidth, 1, 48, n => draft.Look = draft.Look with { BoxWidth = n });
            Number("画笔宽度（像素）", draft.Look.PenWidth, 1, 128, n => draft.Look = draft.Look with { PenWidth = n });
            Number("马赛克块大小（像素）", draft.Look.MosaicSize, 2, 128, n => draft.Look = draft.Look with { MosaicSize = n });
            DecimalRow("文字大小（像素）", (decimal)draft.Look.TextPixels, 8, 96, n => draft.Look = draft.Look with { TextPixels = (float)n });
        }

        private void SavingPage()
        {
            ActionRow("PNG 默认保存目录", "选择目录…", () => ChooseFolder(path => draft.SaveFolder = StoredPlace(path)));
            Info(string.IsNullOrWhiteSpace(draft.SaveFolder) ? "使用默认保存目录。" : ResolvePlace(draft.SaveFolder));
            Group("快速保存");
            var preview = Label("");
            void Refresh()
            {
                try { preview.Text = Path.Combine(draft.Quick.DirectoryPath(), draft.Quick.Name(320, 180, DateTime.Now)); }
                catch (Exception ex) { preview.Text = ex.Message; }
            }
            Field("输出目录（留空使用桌面）", draft.Quick.Folder,
                s => { draft.Quick = draft.Quick with { Folder = draft.Quick.EditedFolder(s.Trim()) }; Refresh(); }, 4096);
            Field("文件名模板", draft.Quick.Template, s => { draft.Quick = draft.Quick with { Template = s }; Refresh(); }, 512);
            ActionRow("选择快速保存目录", "浏览文件夹…", () => ChooseFolder(path =>
                draft.Quick = draft.Quick with { Folder = draft.Quick.EditedFolder(path) }));
            view.Rows.Children.Add(preview);
            Refresh();
            Info("文件名支持日期时间、%width%、%height% 和 %uuid%。相对目录从程序所在位置计算。");
            Select("遇到同名文件", ["添加数字后缀", "覆盖同名文件"], draft.Quick.Overwrite ? 1 : 0, i => draft.Quick = draft.Quick with { Overwrite = i == 1 });
            Switch("保存后通知，点击定位文件", draft.Quick.Notify, b => draft.Quick = draft.Quick with { Notify = b });
            Group("自动保存");
            Switch("自动留存成品图", draft.Archive.Enabled, b => draft.Archive = draft.Archive with { Enabled = b });
            Field("留存目录", draft.Archive.Folder, s => draft.Archive = draft.Archive with { Folder = s.Trim() }, 4096);
            ActionRow("选择留存目录", "浏览文件夹…", () => ChooseFolder(path => draft.Archive = draft.Archive with { Folder = StoredPlace(path) }));
            Field("文件名模板", draft.Archive.Template, s => draft.Archive = draft.Archive with { Template = s }, 512);
            Switch("覆盖同名文件", draft.Archive.Overwrite, b => draft.Archive = draft.Archive with { Overwrite = b });
            Number("保留天数（0 不清理）", draft.Archive.KeepDays, 0, 365, n => draft.Archive = draft.Archive.WithDays(n));
            Group("留存操作");
            void Event(string text, ArchiveTrigger flag) => Switch(text, draft.Archive.Triggers.HasFlag(flag),
                b => draft.Archive = draft.Archive with { Triggers = b ? draft.Archive.Triggers | flag : draft.Archive.Triggers & ~flag });
            Event("复制", ArchiveTrigger.Copy);
            Event("贴图", ArchiveTrigger.Pin);
            Event("识别文字", ArchiveTrigger.Ocr);
            Event("翻译截图", ArchiveTrigger.Translate);
            Event("手动或快速保存", ArchiveTrigger.Save);
            Event("长截图", ArchiveTrigger.Long);
            Event("进入编辑器", ArchiveTrigger.Edit);
        }

        private async Task ChooseFolder(Action<string> accept)
        {
            var offset = view.Body.Offset;
#if CLASSIC_NATIVE
            if (testPreferenceFolder != null) accept(testPreferenceFolder);
            else
#endif
            {
                using var folder = (await view.StorageProvider.OpenFolderPickerAsync(
                    new FolderPickerOpenOptions { Title = "选择目录", AllowMultiple = false })).FirstOrDefault();
                if (folder?.TryGetLocalPath() is not string path) return;
                accept(path);
            }
            Display(page);
            view.Body.Offset = offset;
        }

        private static TextBlock Label(string text) => new()
        {
            Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
        };
        private void Group(string title) => view.Rows.Children.Add(new TextBlock { Text = title, Classes = { "group" } });
        private void Info(string text)
        {
            var label = Label(text);
            label.Classes.Add("hint");
            view.Rows.Children.Add(label);
        }
        private Border Row(string title, Control control)
        {
            AutomationProperties.SetName(control, title);
            if (control is Button button && control is not ToggleButton)
            {
                button.Width = 188;
                button.MinHeight = 38;
                button.VerticalContentAlignment = VerticalAlignment.Center;
            }
            control.VerticalAlignment = VerticalAlignment.Center;
            var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 16 };
            Grid.SetColumn(control, 1);
            row.Children.Add(Label(title));
            row.Children.Add(control);
            var card = new Border { Classes = { "card" }, Child = row };
            view.Rows.Children.Add(card);
            return card;
        }
        private ToggleButton Switch(string title, bool enabled, Action<bool> set, string? unavailable = null, bool compactReason = false)
        {
            var toggle = new ToggleButton { Classes = { "switch" }, IsChecked = enabled, IsEnabled = unavailable == null };
            toggle.Click += (_, _) => set(toggle.IsChecked == true);
            var card = Row(title, toggle);
            if (unavailable != null)
            {
                AutomationProperties.SetHelpText(toggle, unavailable);
                if (compactReason) ToolTip.SetTip(card, unavailable);
                else Info(unavailable);
            }
            return toggle;
        }
        private void Select(string title, string[] values, int index, Action<int> set)
        {
            var select = new ComboBox { Width = 188, ItemsSource = values, SelectedIndex = index };
            select.SelectionChanged += (_, _) => { if (select.SelectedIndex >= 0) set(select.SelectedIndex); };
            Row(title, select);
        }
        private void Number(string title, decimal value, int min, int max, Action<int> set) =>
            DecimalRow(title, value, min, max, n => set((int)n), "0");
        private void DecimalRow(string title, decimal value, int min, int max, Action<decimal> set, string format = "0.###")
        {
            var input = new NumericUpDown { Width = 188, Minimum = min, Maximum = max, Increment = 1,
                Value = value, FormatString = format, ClipValueToMinMax = true };
            input.ValueChanged += (_, _) => { if (input.Value is decimal n) set(n); };
            Row(title, input);
        }
        private TextBox Field(string title, string text, Action<string> set, int length, bool multiline = false, bool secret = false)
        {
            var input = new TextBox { Width = multiline ? 320 : 188, Text = text, MaxLength = length,
                AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap };
            if (multiline) input.Height = 140;
            if (secret) input.PasswordChar = '●';
            SaveWindow.ConfigureEditor(input);
            input.TextChanging += (_, _) => set(input.Text ?? "");
            Row(title, input);
            return input;
        }
        private void ActionRow(string title, string label, Func<Task> work)
        {
            var button = new Button { Content = label, MinWidth = 120 };
            button.Click += async (_, _) => await Run(work);
            Row(title, button);
        }
        private void Link(string title, string label, string url) =>
            ActionRow(title, label, () => host.OpenAboutLink(view, url));
    }
}
