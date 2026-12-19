> 🌐 [English](README.md) | [简体中文](README_zh.md)

# NeeView+

NeeView+ is an enhanced build of [NeeView](https://github.com/neelabo/NeeView) that adds AI model-based image enhancement. It keeps all of NeeView's image and compressed-file reading features while using AI models to enlarge and improve images.

This is an independent modification and is not affiliated with the upstream NeeView project.

## Features

- **AI image enhancement**: waifu2x / Real-CUGAN / Real-ESRGAN via ncnn + Vulkan GPU
- Selectable GPU device; Vulkan required (no CPU fallback)
- Grayscale-pixel clamping to reduce color blocks / color casts after upscaling
- AI upscale switch in the Effects panel, saved with Effect profiles; toggle command (default Ctrl+Shift+R, customizable)
- Upscaled results also go through the resize filter (Lanczos interpolation, optional unsharp mask)
- Fast preload plus memory/disk cache; cache format JPEG or PNG
- Everything from upstream NeeView: bmp/jpg/gif/tiff/png/webp/ico/WIC images, zip/rar/7z/lzh/cbz/cbr/cb7, recursive archives, PDF, video playback, touch, mouse gestures, key and gesture customization, drag-to-move/rotate/scale, loupe, facing mode, full screen, slide show, Susie plugins, script extensions

## System Requirements

- Windows 10 64-bit or higher
- A GPU with Vulkan support (required for AI image enhancement)

## Installation

1. Download the portable zip from [Releases](https://github.com/ruzhe85/NeeView-Plus/releases) and extract it.
2. Run `NeeView.exe`. Configuration, history and other user data are stored in the `Profile` folder; updating only the program files preserves your settings.
3. **AI models are distributed separately** (not bundled). Download a model pack and place it under `upscale\models`. Any subfolder name works: the app scans every folder there for a matching `.param` + `.bin` pair and detects the engine from the `.param` file. You can also put the files directly in `upscale\models`. Then select the model in Settings -> AI Upscale -> Model.
4. To uninstall, simply delete the folder.

## Development Environment

- Visual Studio 2026
  - .NET Desktop Development
  - Desktop development in C++

## Project

- [github.com/ruzhe85/NeeView-Plus](https://github.com/ruzhe85/NeeView-Plus)

Please report issues and feature requests in the repository's Issues.

## License

NeeView+ is distributed under the MIT License, same as upstream NeeView.

- Based on NeeView — Copyright (c) 2016-2026 Ito Mitsuhiro (nee)
- Modifications Copyright (c) 2026 Ruzhe

See [LICENSE](LICENSE). The in-app About page shows license notes in Chinese/English (`README.zh-Hans.html` / `README.html`).

### AI Components

- ncnn — BSD-3-Clause, <https://github.com/Tencent/ncnn>
- waifu2x-ncnn-vulkan / Real-CUGAN / Real-ESRGAN models — see the respective model authors for licenses.
