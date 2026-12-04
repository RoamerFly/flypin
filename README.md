# FlyPin

FlyPin 是一个 Windows 截图与复拍工作台。框选一块屏幕，标出需要关注的位置，保存基准。界面更新后再拍一次，用滑杆查看前后变化，连同备注一起复制给同事。

![FlyPin 工作台](assets/workbench.png)

## 开始使用

1. 把 Windows x64 便携包完整解压到可写目录，双击 `FlyPin.exe`。搬移或备份时，将同级的 `env` 文件夹一起带走。系统需提供 .NET Framework 4.8。
2. 点 **开始截图** 或按 **F1**。拖动框选区域，单击选取整个窗口。F2 切换原生控件吸附，Ctrl+A 选取整个桌面，M 显示像素放大镜；C 复制 HEX 色值，Shift+C 复制 RGB 色值。用 Tab 切换椭圆、自由选区、多边形或多区域模式。多边形及多区域按 Enter 完成，Esc 取消。
3. 松开鼠标后，拖动选区内部可移动，拖动边或角可调整大小。点底部的 **编辑** 打开工作台，**问答** 将选区交给对话浮窗。底部也可以直接复制、导出为 PNG、JPEG、BMP、TIFF、静态 GIF 或单页 PDF，或将图片置顶。按住贴图拖动，双击或按 Esc 关闭。全局 **Ctrl+2** 可将剪贴板图片或纯文本贴到桌面上。
4. 点 **保存为基准**。保持目标窗口可见，完成修改后点 **复拍原位置**。窗口平移后选区会随之移动。原应用重新打开时，可用 **重新定位复拍** 指向相同尺寸、相同 DPI 的窗口。
5. 拖动滑杆，左边是基准，右边是复拍。橙色标出了有明显像素变化的区域。要排除时钟等动态内容，用 **忽略差异区域** 框住它，结果会重新计算。
6. 写下备注，选 **复制图文反馈**。剪贴板同时包含图片和纯文本，目标应用决定粘贴哪种格式。复拍后用 **保存 PNG** 可导出带备注的并排对照图。

## 截图问答

1. 按 **F1** 框住题目，调整选区后点底部带气泡图标的 **问答**。
2. 首次使用时，点浮窗右上角的 **模型连接**。填入支持图片输入的 Chat Completions 完整接口地址、服务商提供的模型 ID，以及该接口需要的 API 密钥。使用 DeepSeek 官方服务时，接口地址可填 `https://api.deepseek.com/chat/completions`；请按账户实际支持的视觉模型填写 ID。[接口文档](https://api-docs.deepseek.com/api/create-chat-completion/)
3. 在顶部的 **统一要求** 写下想沿用的指令，例如「先给出正确选项，再用一句话解释原因」。首张截图可补充问题，点 **发送** 即可。
4. 点 **继续截图**，选区调整好后按 **Enter** 或点 **问答**。这张截图会发到当前对话。也可以照常用 F1 截图，再决定是否点问答。等待回答期间可以继续截图，后续问题按顺序发送。底部输入框支持文字追问、Enter 发送、Shift+Enter 换行。
5. 服务报错时，浮窗保留待发内容，点 **重试** 即可。**新对话** 清空当前问答并保留统一要求。关闭浮窗会结束会话并取消在途请求。

统一要求、接口地址和模型 ID 保存在 `env/data/settings.xml`。API 密钥及对话仅在本次浮窗中保留。普通截图历史仍遵循设置中的保留数量。模型请求包含当前统一要求和近期上下文，最多回传前 12 轮，图片较大时会减少回传轮数；浮窗内仍可向上查看更早的记录。

## 本地行为

工作台右上角和托盘右键菜单都提供 **设置** 入口。左侧选择系统、外观、截图、贴图、保存、标注或快捷键类别，修改后点 **应用设置**。可导出和导入 XML，或将草稿恢复到默认值。标注样式作用于新画的标记。

右键托盘图标可延时截图、按预设尺寸截图、截图并复制、恢复上次关闭的贴图、隐藏或关闭贴图。**贴图组** 保存本次会话中可见贴图的组合。可在设置里开启登录启动、全屏暂停快捷键，或调整贴图透明度。

![FlyPin 系统设置](assets/settings.png)

[查看托盘菜单](assets/tray-menu.png)

- 标注工具包括箭头、矩形、椭圆、画笔、文字、序号、高亮、马赛克和实色遮挡。未在备注框内输入时，Ctrl+C 复制图片，Ctrl+S 保存，Ctrl+Z 撤销最后一项标注。
- F1 或 Ctrl+2 被占用时，状态栏会提示，可从窗口或托盘启动对应操作。快捷键释放后，在托盘菜单点 **重新注册快捷键**。
- 关闭主窗口会收至托盘，双击图标可恢复。从托盘菜单选择 **退出 FlyPin** 可完全退出。
- **保存为基准** 使用一个可覆盖的本地槽位，位于 `env/data/baseline.flypin`。其中包含所选区域、备注、标注和最近一次复拍。保存新的基准将替换上一份。
- 复拍采集屏幕可见内容。请先恢复被最小化的窗口并移开遮挡物。横跨多个窗口的选区按固定屏幕坐标处理。更换缩放比例或改变窗口大小后，请重新选区。

## 截图工具

| 想做什么 | 从哪里开始 |
| --- | --- |
| 提取文字、表格或二维码 | 截图后选 **识别图片文字**、**表格转 Excel** 或 **识别二维码 / 条码**。文字可校对后导出 TXT、Markdown 或 Word。有清晰格线的表格可按单元格导出 XLSX 或 CSV。简体中文和英文 OCR 均在本机运行。 |
| 截长图、录制画面 | 先在目标窗口框选区域，再点 **长截图 / 录屏…**。长图支持向下或向右拼接；MP4 录制可选择系统声音、默认麦克风或两者混音。三种格式均可添加摄像头画中画，位置可选四角。GIF 和动态 WebP 仅包含画面。已有图片可用 **多图拼接…** 横向或纵向拼合。 |
| 在桌面持续查看某个区域 | 选取窗口内的区域，从 **长截图 / 录屏…** 中选择 **实时窗口贴图**。普通贴图可用滚轮缩放。 |
| 找回先前的截图 | 在托盘右键菜单中打开 **截图历史…**。默认保留 30 张，可在设置中调整，设为 0 可停止记录新截图。 |
| 翻译、识别公式或还原版面 | 在 **设置 → 视觉识别** 配置兼容接口和视觉模型。打开 **翻译 / 公式 / 版面**，点击 **发送截图并识别** 后才会发送当前图片。访问密钥仅在当次窗口中使用。 |

## 便携目录

```text
FlyPin.exe
env/
  bin/        node.exe、ffmpeg.exe
  lib/        条码识别与 WASAPI 音频组件
  ocr/        识别程序、WASM 引擎和简体中文、英文模型
  data/       settings.xml、baseline.flypin、history/
  temp/       临时识别图片与任务文件
  licenses/   随附组件的许可文本
```

以上路径以正在运行的 EXE 为起点。移动到其他目录后，原有配置、历史和基准跟随生效。用户导出的图片和录屏保存在保存对话框选定的位置。若曾启用 Windows 登录启动，搬移后请在新位置的设置中关闭再开启，以更新系统注册的启动路径。旧版本的本地配置和基准可在退出程序后从 `%LOCALAPPDATA%\FlyPin` 复制到新目录的 `env/data`。

## 从源码构建和打包

在 64 位 Windows 的项目目录中，用 PowerShell 执行以下命令，将示例路径替换为本机文件。指定 Windows x64 的 Node.js 和独立 FFmpeg 可执行文件，FFmpeg 需支持 gdigrab、libx264 和 libwebp_anim。构建脚本首次下载并校验 OCR 核心包、语言模型和 ZXing.Net，随后复用本地组件。

```powershell
.\build.ps1 -NodePath 'C:\tools\node\node.exe' -FfmpegPath 'C:\tools\ffmpeg\bin\ffmpeg.exe'
.\package.ps1 -OutputPath '..\FlyPin-Windows-x64-portable.zip'
```

打包脚本只收录运行文件和许可，并提供空的 `env/data` 和 `env/temp`。如果工具供应方单独分发许可，请将文件放到 `env/licenses/Node-LICENSE.txt` 和 `env/licenses/FFmpeg-LICENSE.txt` 后打包。

## 桌面验证

在已登录的 Windows 桌面运行。第一组测试覆盖屏幕选区、复拍、差异标注、配置和托盘。第二组使用可滚动、会变色的测试窗口，生成长图、OCR 文档、表格和三种录屏文件。

```powershell
$qa = New-Item -ItemType Directory -Force -Path '.\env\temp\verification'
& .\FlyPin.exe --self-test (Join-Path $qa.FullName 'desktop.txt') | Out-Null
& .\FlyPin.exe --media-test $qa.FullName | Out-Null
Get-Content (Join-Path $qa.FullName 'desktop.txt'), (Join-Path $qa.FullName 'result.txt')
```


若要验证系统声音和画中画，在同一测试目录运行以下命令。测试播放约一秒钟的 997 Hz 音调，从 Windows 默认播放设备回录，经 AAC 编码后解码检测音调，再逐角核对四种合成画面的像素。麦克风和摄像头在正常录制界面由用户打开。

```powershell
& .\FlyPin.exe --recording-test $qa.FullName | Out-Null
Get-Content (Join-Path $qa.FullName 'recording.txt')
```


截图问答的接口回归使用本机回环测试服务，覆盖调整选区、连续截图、图片内容、文字追问、带密钥发送、重试以及关闭取消。可在源码目录中复测已打包的程序。

```powershell
.\tests\verify-chat.ps1 -OutputDirectory "$env:TEMP\FlyPin-chat-test" -ProgramPath '.\FlyPin.exe'
```
