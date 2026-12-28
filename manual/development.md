# FlyPin 开发与验证

以下命令均从仓库根目录运行。[返回项目首页](../README.md)

## 从源码构建和打包

FlyPin 自有代码按 [GPL-3.0-only](../LICENSE) 分发。对外提供二进制、安装包或增量更新之前，请按[第三方许可与分发说明](../THIRD_PARTY_NOTICES.md)核对精确版本的源码、构建脚本及许可。内部打包不会自动生成完整对应源码。

Windows 客户端使用 .NET Framework 4.8。构建从 NuGet 获取并校验 MIT 许可的 NAudio.Core 和 NAudio.Wasapi 2.2.1，内嵌到 EXE，兼容仅更新 EXE 的安装方式。旧版 NAudio.dll 不再随包分发。打包前请重新构建，确保 env/licenses 中的声明与本次构建一致。

在 64 位 Windows 的项目目录中，用 PowerShell 执行以下命令，将示例路径替换为本机文件。指定 Windows x64 的 Node.js 和独立 FFmpeg 可执行文件，FFmpeg 需支持 gdigrab、FFV1、libx264、libwebp_anim、drawtext 和 setpts 的 strip_fps 选项。构建脚本首次下载并校验 OCR 核心包、语言模型和 ZXing.Net，随后复用本地组件。

```powershell
.\build.ps1 -NodePath 'C:\tools\node\node.exe' -FfmpegPath 'C:\tools\ffmpeg\bin\ffmpeg.exe'
.\package.ps1
```

默认输出到项目内的 `artifacts/releases/`，文件名包含版本号。完整测试包以 `full.zip` 结尾，公开发布包以 `portable.zip` 结尾。可用 `-OutputPath` 指定其他文件名。验收输出放在 `artifacts/verification/`，本机试用版放在 `artifacts/trials/`。Git 忽略整个 `artifacts/` 目录。

打包脚本只收录运行文件和许可，并提供空的 `env/data` 和 `env/temp`。如果工具供应方单独分发许可，请将文件放到 `env/licenses/Node-LICENSE.txt` 和 `env/licenses/FFmpeg-LICENSE.txt`。公开发布使用 `package.ps1 -PublicRelease`，包中提供录屏组件安装脚本。开发时可用默认打包模式生成带本机 FFmpeg 的完整测试包。

### 维护版本更新

`build.ps1` 默认从 `app.manifest` 读取版本，发布流水线可用 `-Version` 传入标签对应的三段版本号。运行 `pwsh -File tests/verify-update.ps1` 可验证签名下载、安装、回退和 `env` 保留。

GitHub Actions 的 **Windows portable release** 支持手动构建和 `v*.*.*` 标签发布。发布前添加对应的 `release-notes/v<版本>.md`，并在仓库 Actions secrets 配置 `FLYPIN_UPDATE_SIGNING_KEY`，值为与 `assets/update-public-key.xml` 配对的 Base64 PKCS#8 私钥。仓库只保存公钥。应妥善保管原私钥，已发布的客户端通过内置公钥验证后续更新。

发布包含 Windows x64 便携 ZIP、`SHA256SUMS.txt`、更新用 EXE 和签名清单 `latest.json`。需要升级 `env` 中的运行组件时，将 `release-notes/update-minimum-version.txt` 改成首个附带这些组件的版本。更早的客户端会引导用户下载便携 ZIP。

## 桌面验证

在已登录的 Windows 桌面运行。第一组测试覆盖屏幕选区、复拍、差异标注、配置和托盘。第二组使用可滚动、会变色的测试窗口，生成长图、OCR 文档、表格和三种录屏文件。

```powershell
$qa = New-Item -ItemType Directory -Force -Path '.\env\temp\verification'
& .\FlyPin.exe --self-test (Join-Path $qa.FullName 'desktop.txt') | Out-Null
& .\FlyPin.exe --media-test $qa.FullName | Out-Null
Get-Content (Join-Path $qa.FullName 'desktop.txt'), (Join-Path $qa.FullName 'result.txt')
```


若要验证系统声音和画中画，在同一测试目录运行以下命令。测试播放约一秒钟的 997 Hz 音调，从 Windows 默认播放设备回录，经 AAC 编码后解码检测音调，并验证暂停续录、首尾帧裁剪、音视频变速、时间与进度叠加、快速 MP4 和四角画中画。麦克风和摄像头在正常录制界面由用户打开。

```powershell
& .\FlyPin.exe --recording-test $qa.FullName | Out-Null
Get-Content (Join-Path $qa.FullName 'recording.txt')
```


截图问答的接口回归使用本机回环测试服务，覆盖调整选区、连续截图、图片内容、文字追问、带密钥发送、重试以及关闭取消。可在源码目录中复测已打包的程序。

```powershell
.\tests\verify-chat.ps1 -OutputDirectory "$env:TEMP\FlyPin-chat-test" -ProgramPath '.\FlyPin.exe'
```

贴图回归在独立目录运行，核对屏幕原位贴图、变换和裁取后的像素、图片保存窗口、穿透命中、分组和搬移后的会话。加上 `-ContentOnly` 可单独验证颜色解析、文件选择、翻页和路径恢复，以及选区键盘调整后的输出像素。该模式使用测试数据对象和示例画面。

```powershell
.\tests\verify-pins.ps1 -OutputDirectory "$env:TEMP\FlyPin-pin-test" -ProgramPath '.\FlyPin.exe'
```

同一脚本加 `-RefreshOnly`，可在测试窗口里验证实时预览、刷新定格、导出像素和跨进程的鼠标指针设置。加 `-RecordingInkOnly` 可解码普通与快速 MP4，检查录制中的笔迹。

使用 `-LayoutOnly` 可验证按钮拖动、三种显示位置、移至新目录后的布局、OCR 剪贴板结果以及本地翻译接口接收的裁切图。

使用 `-OutputOnly` 可验证快速保存的图像、重名处理与系统打印。打印回归使用 Microsoft Print to PDF，由 Poppler 的 `pdfinfo` 与 `pdftoppm` 检查页数、方向和栅格化后的页面。

标注回归使用独立安装目录，验证画布选择、折线节点、样式、序号重排、撤销重做、清空、绘制中保存基准和复拍，以及搬移重启后的像素。也会比对 EXE 的多尺寸图标、窗口和托盘图标。

```powershell
.\tests\verify-annotations.ps1 -OutputDirectory "$env:TEMP\FlyPin-annotation-test" -ProgramPath ".\FlyPin.exe"
```

长截图回归通过独立进程显示滚动窗口，验证工具栏入口、原生横向与纵向滚轮、固定栏、回退裁剪，并将输出与源文档逐像素比对。

```powershell
.\tests\verify-scroll.ps1 -OutputDirectory "$env:TEMP\FlyPin-scroll-test" -ProgramPath ".\FlyPin.exe"
```
