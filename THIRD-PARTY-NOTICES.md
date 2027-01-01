# 第三方组件声明（Third-Party Notices）

OpenNVR 查看器（OpenNvrViewer）以 MIT 许可证开源发布（见 [LICENSE](LICENSE)）。
发布包（`OpenNvrViewer-*-win-x64.zip`）内含以下第三方组件，各自适用其原始许可证：

## .NET 8 / WPF（自包含运行时）

- 版权：© .NET Foundation and Contributors
- 许可证：MIT — <https://github.com/dotnet/runtime/blob/main/LICENSE.TXT>
- 文件：`*.dll`（`coreclr.dll`、`hostfxr.dll`、`PresentationFramework.dll` 等）

## LibVLCSharp / LibVLCSharp.WPF

- 版权：© Videolan and Contributors
- 许可证：LGPL-2.1 — <https://github.com/videolan/libvlcsharp/blob/3.x/COPYING>
- 文件：`LibVLCSharp.dll`、`LibVLCSharp.WPF.dll`

## LibVLC（VideoLAN.LibVLC.Windows 3.0.24）

- 版权：© VideoLAN and VLC authors
- 许可证：LGPL-2.1-or-later — <https://www.videolan.org/legal.html>
- 源码：<https://code.videolan.org/videolan/vlc>
- 文件：`libvlc\win-x64\libvlc.dll`、`libvlccore.dll`、`plugins\*`、`lua\*`、`hrtfs\*`
- 说明：LibVLC 以未修改的官方 NuGet 二进制形式随包分发；根据 LGPL，你可以用兼容版本替换这些 DLL。

## Tesseract 5.2.0（Tesseract .NET 封装）

- 版权：© Tesseract OCR contributors；.NET wrapper © Tesseract OCR .NET contributors
- 许可证：Apache-2.0 — <https://github.com/tesseract-ocr/tesseract/blob/main/LICENSE>
- 项目：<https://github.com/charlesw/tesseract>
- 文件：`Tesseract.dll`、`x64\tesseract50.dll`、`x64\leptonica-1.82.0.dll`
- 说明：仅用于在本机识别回放画面中的摄像头 OSD 时间，所有图像均在本机处理，不联网上传。

## tessdata_fast — English traineddata

- 版权：© tessdata_fast contributors（源自 tessdata_best，Apache-2.0）
- 许可证：Apache-2.0 — <https://github.com/tesseract-ocr/tessdata_fast/blob/main/LICENSE>
- 项目：<https://github.com/tesseract-ocr/tessdata_fast>
- 文件：`tessdata\eng.traineddata`

## FFmpeg（不随包分发）

- FFmpeg 仅作为**外部程序**由用户自行安装，本项目不包含、不链接、不重新分发其二进制文件。
- 许可证取决于所用构建（LGPL-2.1+ 或 GPL-2.0+）— <https://ffmpeg.org/legal.html>
- 下载：<https://ffmpeg.org/download.html> / <https://www.gyan.dev/ffmpeg/builds/>

## 本项目源码

- 许可证：MIT — 见 [LICENSE](LICENSE)
- 作者：liushQAQ · <https://github.com/liushQAQ>
