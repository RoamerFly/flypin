# FlyPin 第三方许可与分发说明

FlyPin © 2026 RoamerFly 及各贡献者。FlyPin 自有代码采用 GNU GPL 第 3 版，仅此版本（SPDX-License-Identifier: GPL-3.0-only）。软件按现状提供，在适用法律允许的范围内不提供担保。完整条款见同目录的 LICENSE 或 FlyPin-LICENSE.txt。

上游组件、运行库、模型、协议头文件和第三方示例内容保留原有版权及许可。本清单说明主要组件及查找位置，具体发行包以对应版本的组件清单和原始许可文本为准。

| 组件 | 使用方式与许可材料 |
| --- | --- |
| [NAudio 2.2.1](https://github.com/naudio/NAudio/blob/v2.2.1/license.txt) | Core 和 Wasapi 均为 MIT。Windows 旧架构内嵌两个程序集，许可见 `env/licenses/NAudio-LICENSE.txt`。跨平台架构的 Windows 录制组件见 `env/notices/recorder`。历史 1.10.0 版本仍按原 Ms-PL 许可处理。 |
| [ZXing.Net 0.16.11](https://github.com/micjahn/ZXing.Net) | 条码识别，Apache-2.0。见 ZXing-LICENSE.txt 或 NuGet 组件声明。 |
| [Tesseract.js Core](https://github.com/naptha/tesseract.js-core) 和 [tessdata_fast](https://github.com/tesseract-ocr/tessdata_fast) | 本地识别引擎和模型，见 `env/ocr/LICENSE`、`env/licenses/OCR-LICENSE.txt`。 |
| [Node.js](https://nodejs.org/) | 独立 OCR 进程，运行时与内含依赖声明见 `env/licenses/Node-LICENSE.txt`。 |
| [.NET](https://github.com/dotnet/runtime)、[Avalonia](https://github.com/AvaloniaUI/Avalonia) 及 NuGet 依赖 | 自包含包按运行平台生成组件版本、哈希、许可和上游声明。主程序见 `env/notices/inventory.json`，录制程序见 `env/notices/recorder`，独立更新宿主见其 notices 目录。 |
| [FFmpeg](https://ffmpeg.org/legal.html) | 独立进程。当前固定构建使用 GPL 许可，见 `env/licenses/FFmpeg-LICENSE.txt` 或 `FFmpeg-GPL-3.txt`。Windows 使用 Gyan 8.1.1 full，Linux 和 macOS 从 imageio-ffmpeg 0.8.2 按架构提取，另附其上游许可。 |
| Linux 桌面组件 | wl-copy 的原始源码、COPYING 和构建脚本位于 `env/licenses/wl-clipboard`。PipeWire 头文件声明见 `env/licenses/PipeWire-headers.txt`。 |

## 获取源码

项目主页为 <https://github.com/RoamerFly/flypin>。请按所下载版本的发布说明查找匹配的源码、补丁和构建脚本。历史版本、当前开发分支及不同架构的二进制文件可能有差异。保留上游许可和声明，不能将第三方代码视为可由 FlyPin 单独重新授权的内容。

## 分发前核对

1. 对每个实际交付的版本和架构留存源代码、构建及安装脚本、上游版本、修改记录、构建配置和文件摘要。核实图片、字体、模型等素材的分发依据。
2. 在线分发时，在二进制下载处同时提供无额外费用、可实际下载的完整对应源码，明确标注版本。独立更新包和单文件更新也要覆盖。按适用许可证一并提供必要的安装信息。
3. 对 FFmpeg 等随附的 GPL 组件，核对各架构实际构建、启用的库及补丁，备齐对应源码和生成该构建所需的脚本。NuGet 清单、上游主页、预编译 ZIP 或 wheel 地址均不能代替对应源码。无法对应的构建先更换为可复现且附带源码的构建，再对外分发。
4. 在干净环境检查许可文件、源码下载及重建流程。内部测试包通过清单校验只说明所检查的文件一致，仍需完成上述发行核对。
