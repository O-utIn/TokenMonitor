# TokenMonitor

一个轻量级的 macOS 菜单栏与桌面悬浮窗（HUD）工具，用于实时监控本地 AI 编程助手（Antigravity、Codex、WorkBuddy、DeepSeek 等）的运行状态与 Token / 额度用量。

## 核心特性

- **菜单栏 + 悬浮窗 HUD**：无 Dock 图标的轻量级常驻体验，支持点击菜单栏图标快速显示/隐藏浮窗。
- **内置主流工具监控**：
  - **Antigravity**：自动探测 `~/.local/bin/agy`、`/opt/homebrew/bin/agy`、`/usr/local/bin/agy` 并获取额度与重置时间。
  - **Codex**：自动解析 `~/.codex/sessions` 会话用量与限额。
  - **WorkBuddy（国内版 / 海外版）**：支持本地配额文件监控。
  - **DeepSeekHarness**：支持通过设置页面直接配置 `DEEPSEEK_API_KEY`（保存至 `~/.config/tokenmonitor/deepseek_api_key`）并查询账户余额。
- **可视化设置页面**：
  - 支持一键启用/禁用内置工具（状态持久化至 `UserDefaults`）。
  - 支持通过表单新增、编辑、删除自定义工具，兼容 `~/.config/tokenmonitor/providers/*.json`。
  - 内置「测试配额命令 / 文件」功能，可实时预览 JSON 解析结果。

## 环境要求

### macOS 版
- **直接运行（普通用户）**：
  - macOS 14.0 及更高版本（前往 [Releases](https://github.com/O-utIn/TokenMonitor/releases) 页面下载发布版 `TokenMonitor.zip`，解压后即可直接运行 `TokenMonitor.app`，无需安装 Xcode 或 Swift）
- **从源码构建（开发者）**：
  - macOS 14.0 及更高版本
  - Swift 5.9+ / Xcode Command Line Tools（如未安装，可在终端执行 `xcode-select --install` 获取，无需安装完整版 Xcode）

### Windows 版（位于 `windows/TokenMonitor/`）
- **直接运行（普通用户）**：
  - Windows 10 / 11（可单文件发布为独立 `.exe`）
- **从源码构建（开发者）**：
  - Windows 10 / 11
  - [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

## 快速开始

### macOS
```bash
git clone https://github.com/O-utIn/TokenMonitor.git
cd TokenMonitor
./build_app.sh && open TokenMonitor.app
```

### Windows
```powershell
git clone https://github.com/O-utIn/TokenMonitor.git
cd TokenMonitor\windows\TokenMonitor
dotnet run

# 或发布为单文件独立可执行程序（无需目标机器安装 .NET）
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

## 自定义工具配置

自定义工具配置文件存放于 `~/.config/tokenmonitor/providers/<id>.json`，也可以直接在应用的 **设置**（右上角齿轮图标或菜单栏右键 -> 设置...）中可视化添加与测试。

配额命令或配额文件需输出符合以下格式的 JSON：

```json
{
  "used": 25000,
  "limit": 100000,
  "remaining": 75000,
  "unit": "tokens",
  "modelName": "DeepSeek-V3",
  "resetDescription": "每日 00:00 重置",
  "statusMessage": "运行正常"
}
```
