> 🌐 [English](README.md) | [简体中文](README_zh.md)

# NeeView+

NeeView+ 是基于 [NeeView](https://github.com/neelabo/NeeView) 的增强版本，新增基于 AI 模型的图像增强功能。它完整继承了 NeeView 的图片/压缩包阅读能力，并通过 AI 模型对图像进行放大与画质增强。

本项目为独立修改版本，与上游 NeeView 项目无关联。

## 功能特性

- **AI 图像增强**：waifu2x / Real-CUGAN / Real-ESRGAN，基于 ncnn + Vulkan GPU
- 可选择 GPU 设备；必须使用 Vulkan（不提供 CPU 回退）
- 近灰度像素钳位，减少图像放大后出现的色块与偏色
- 效果面板提供 AI 超分开关，随效果档案保存；支持切换命令（默认 Ctrl+Shift+R，可自定义快捷键）
- 超分结果同样经过缩放滤镜（Lanczos 插值、可选 USM 锐化）
- 快速预读 + 内存/磁盘缓存；缓存格式可选 JPEG 或 PNG
- 完整继承上游 NeeView 特性：bmp/jpg/gif/tiff/png/webp/ico/WIC 图片、zip/rar/7z/lzh/cbz/cbr/cb7、递归压缩包、PDF、视频播放、触摸操作、鼠标手势、按键与手势自定义、拖拽移动/旋转/缩放、放大镜、双页模式、全屏、幻灯片、Susie 插件、脚本扩展

## 系统要求

- Windows 10 64 位或更高版本
- 支持 Vulkan 的显卡（AI 图像增强必需）

## 安装方式

1. 从 [Releases](https://github.com/ruzhe85/NeeView-Plus/releases) 下载便携版 zip 并解压。
2. 运行 `NeeView.exe`。配置、历史记录等用户数据保存在 `Profile` 文件夹；更新时只替换程序文件即可保留设置。
3. **AI 模型需单独下载**（不随程序内置）：将模型包放到 `upscale\models` 目录下。子文件夹名称不限——程序会扫描该目录下的每个文件夹，只要同时含有 `.param` 和 `.bin` 文件就会自动识别为模型，引擎由 `.param` 内容判定；也可以把文件直接放在 `upscale\models` 根目录。然后在「设置 → AI 超分 → 模型」中选择。
4. 卸载只需删除文件夹。

## 开发环境

- Visual Studio 2026
  - .NET Desktop Development
  - Desktop development in C++

## 项目地址

- [github.com/ruzhe85/NeeView-Plus](https://github.com/ruzhe85/NeeView-Plus)

问题反馈与功能建议请提交到上述仓库的 Issues。

## 许可协议

NeeView+ 与上游 NeeView 一样采用 MIT 许可协议。

- 基于 NeeView — Copyright (c) 2016-2026 Ito Mitsuhiro (nee)
- 修改部分 Copyright (c) 2026 Ruzhe

详见 [LICENSE](LICENSE)。程序内「关于」页的许可说明（中文/英文）见 `README.zh-Hans.html` / `README.html`。

### AI 组件

- ncnn — BSD-3-Clause，<https://github.com/Tencent/ncnn>
- waifu2x-ncnn-vulkan / Real-CUGAN / Real-ESRGAN 模型 — 许可请见各模型作者。
