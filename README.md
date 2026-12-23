# TokenMonitor

一个轻量级的 macOS 菜单栏与桌面悬浮窗（HUD）工具，用于实时监控本地 AI 编程助手（Antigravity、Codex、WorkBuddy、DeepSeek 等）的运行状态与 Token / 额度用量。

## 核心特性

- **菜单栏 + 悬浮窗 HUD**：无 Dock 图标的轻量级常驻体验，支持点击菜单栏图标快速显示/隐藏浮窗。
- **可调浮窗尺寸**：拖动浮窗右下角的手柄即可放大/缩小（宽 260–640、高 180–900，自动限制在屏幕可见区域内），尺寸会被记住，重启后自动恢复。
- **内置主流工具监控**：
  - **Antigravity**：自动探测 `~/.local/bin/agy`、`/opt/homebrew/bin/agy`、`/usr/local/bin/agy` 并获取额度与重置时间。
  - **Codex**：自动解析 `~/.codex/sessions` 会话用量与限额。
  - **WorkBuddy（国内版 / 海外版）**：自动读取客户端本地 IPC（wbipc）获取实时积分额度与重置时间；客户端未启动时沿用上次缓存值。也支持 `~/.config/tokenmonitor/workbuddy_cn_quota.json` / `workbuddy_ai_quota.json` 手动覆盖。
  - **DeepSeekHarness**：支持通过设置页面直接配置 `DEEPSEEK_API_KEY`（保存至 `~/.config/tokenmonitor/deepseek_api_key`）并查询账户余额。
- **可视化设置页面**：
  - 支持一键启用/禁用内置工具（状态持久化至 `UserDefaults`）。
  - 支持自定义工具在浮窗中的展示顺序：在「工具与展示顺序」列表中拖动行或点击 ↑ ↓ 按钮即可调整（内置与自定义工具可混排），顺序会自动保存并同步到浮窗。
  - 支持通过表单新增、编辑、删除自定义工具，兼容 `~/.config/tokenmonitor/providers/*.json`。
  - 内置「测试配额命令 / 文件」功能，可实时预览 JSON 解析结果。

## 环境要求

### macOS 版
- **从源码构建（开发者）**：
  - macOS 14.0 及更高版本
  - Swift 5.9+ / Xcode Command Line Tools（如未安装，可在终端执行 `xcode-select --install` 获取，无需安装完整版 Xcode）

### Windows 版（位于 `windows/TokenMonitor/`）
- **直接运行（普通用户）**：
  - Windows 10 / 11（可单文件发布为独立 `.exe`）
- **从源码构建（开发者）**：
  - Windows 10 / 11
  - [.NET 8 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)（若提示 `No .NET SDKs were found`，可在 PowerShell 执行 `winget install Microsoft.DotNet.SDK.8` 安装，安装后需**重开 PowerShell**）

## 快速开始

普通用户无需从源码构建，可直接前往 **[Releases](https://github.com/O-utIn/TokenMonitor/releases/latest)** 下载对应平台的最新预编译包（macOS 下载 `TokenMonitor-macOS.zip`，Windows 下载 `TokenMonitor-win-x64.zip` 或单文件 `TokenMonitor.exe`）。以下为从源码构建 / 运行的方式。

### macOS
```bash
git clone https://github.com/O-utIn/TokenMonitor.git
cd TokenMonitor
./build_app.sh && open TokenMonitor.app
```

> **从 [Release](https://github.com/O-utIn/TokenMonitor/releases/latest) 下载安装**：`build_app.sh` 会为应用做 ad-hoc 签名，但未做 Apple 公证。
> 首次打开若提示「Apple 无法验证“TokenMonitor”是否包含可能危害 Mac 安全或泄漏隐私的恶意软件」：
> 1. 点击「完成」，打开「系统设置 → 隐私与安全性」，在「安全性」一栏点击「仍要打开」并输入密码；
> 2. 或直接在终端移除隔离标记后双击打开：
> ```bash
> xattr -dr com.apple.quarantine /Applications/TokenMonitor.app
> ```
> （macOS 15 起右键 → 打开不再提供直接放行按钮，需走上述任一方式。）
> 若提示「已损坏，无法打开」，说明下载的是旧版本包，请重新下载最新附件。

### Windows

> **从 [Release](https://github.com/O-utIn/TokenMonitor/releases/latest) 下载安装**：下载 `TokenMonitor-win-x64.zip` 解压后运行，或直接使用单文件 `TokenMonitor.exe`（无需安装 .NET，含应用图标）。

```powershell
git clone https://github.com/O-utIn/TokenMonitor.git
cd TokenMonitor\windows\TokenMonitor
dotnet run

# 或发布为单文件独立可执行程序（无需目标机器安装 .NET）
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

## Windows 读不到额度时如何排查

在 **设置 → 诊断** 中点击「生成诊断报告并复制」，报告会保存到 `~/.config/tokenmonitor/diagnostics.txt` 并复制到剪贴板，发给开发者即可定位。报告只含目录 / 文件名与命令输出，不含任何密钥。

各工具的数据来源：

- **Antigravity**：调用 Antigravity CLI 的 `agy usage --json`。会自动探测 PATH、`%USERPROFILE%\.local\bin`、`%LOCALAPPDATA%\Programs\Antigravity` 等常见位置；未安装 CLI 时无法读取。
- **Codex**：读取 `~/.codex/sessions`（支持 `CODEX_HOME` 环境变量）下最近几个会话 JSONL 中的额度事件；若从未用 Codex CLI 完成过对话则暂无数据。
- **WorkBuddy（国内版 / 海外版）**：通过客户端本地接口只读获取，自动探测用户目录与 `%APPDATA%` / `%LOCALAPPDATA%` 下的客户端数据目录；客户端未启动或未登录时沿用上次缓存。
- **DeepSeekHarness**：需在设置中配置 `DEEPSEEK_API_KEY`（或设置同名环境变量）。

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
