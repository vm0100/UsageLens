<div align="center">
  <img src="src/UsageLens.Desktop/Assets/AppIcon.png" width="96" height="96" alt="UsageLens Logo" />
  <h1>UsageLens</h1>
  <p>纯离线、零侵入的 Antigravity 本地 AI 用量统计与调用明细桌面工具</p>
  <p>
    <a href="https://github.com/vm0100/UsageLens/releases"><img src="https://img.shields.io/github/v/release/vm0100/UsageLens?color=1A73E8" alt="Release" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-blue" alt="MIT License" /></a>
    <img src="https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet" alt=".NET 10" />
    <img src="https://img.shields.io/badge/Avalonia-12.1.6-8B44AC" alt="Avalonia 12" />
    <img src="https://img.shields.io/badge/NativeAOT-macOS%20arm64%20%7C%20Windows%20x64-1A73E8" alt="NativeAOT" />
    <img src="https://img.shields.io/badge/Network-0%20Sockets%20Offline-137333" alt="Pure Offline" />
  </p>
</div>

---

## 安全与隐私边界

UsageLens 严格遵循 **100% 纯离线只读** 原则：

- **零网络请求**：进程全程不创建任何网络套接字，不上传、不遥测、不连本机 `language_server`。
- **零客户端侵入**：不安装任何插件，不修改客户端文件、启动参数或 `argv.json`，不做进程/内存注入。
- **只读扫描源库**：以 `Mode=ReadOnly;Cache=Private;Pooling=false` 方式读取 `~/.gemini/antigravity*` 本地会话数据。
- **独立持久化计量账本**：仅将解码后的聚合指标增量写入应用自有目录的轻量 SQLite WAL 账本（不复制原始对话内容与工具入参），避免上游清理历史会话后统计丢失：
  - macOS：`~/Library/Application Support/UsageLens/ledger.db`
  - Windows：`%LOCALAPPDATA%\UsageLens\ledger.db`

---

## 界面预览

### 托盘胶囊悬浮窗

默认纯托盘驻留（macOS 隐藏 Dock 图标，冷启动约 51 MB），左键图标在菜单栏下方弹出紧凑悬浮窗，支持「今日 / 本周 / 本月」一键切换。

<div align="center">
  <img src="docs/images/tray-popover.png" width="400" alt="托盘胶囊悬浮窗" />
</div>

### 用量统计（宽屏看板）

整合总 Token（万 / 亿中文单位）、4 段式构成条（输入 / 缓存 / 思考 / 输出）、按日/按小时平滑面积趋势、10 通道上下文窗口分布、模型/会话排行、24 小时模型拥堵雷达与月度堆叠统计，支持「今日 / 本周 / 本月」及任意自然日筛选。

<img src="docs/images/usage-stats.png" alt="用量统计宽屏看板" />

### 调用明细 · 按会话轮次时间线

宽屏主从视图 + 虚拟滚动，按会话展示每一轮对话中 Agent 执行的完整链路（LLM 思考、LLM 回复、命令执行、文件读写、MCP 工具、搜索检索、子代理、上下文压缩），直观查看每一步的模型、输出速度（tok/s）、首字延迟（TTFT）、上下文占比、缓存命中与 Token 消耗。

<img src="docs/images/call-details-sessions.png" alt="调用明细按会话视图" />

### 调用明细 · 总汇总与趋势拟合

支持多时间窗与关键词过滤下的累计走势（总 Token / 上下文 / TPS / 首字）及性能趋势散点拟合（LOESS 局部回归 + 95% 置信带 + OLS 线性回归）与模型总览。

<img src="docs/images/call-details-summary.png" alt="调用明细总汇总视图" />

---

## 核心特性

- **双形态交互**：右上角菜单栏/系统托盘胶囊悬浮窗 + 宽屏响应式主面板；关闭主面板即释放视图作用域与 Skia 缓存并回到低占用托盘态，不退出后台同步。
- **事件驱动增量同步**：监听本地数据目录变更（防抖增量写账本）+ 低频兜底巡检，无新数据时零源库解码、零磁盘写入；读侧直接按索引查 `ledger.db` 毫秒级响应。
- **跨平台 NativeAOT**：双端独立极薄宿主工程，分别按需引入 `Avalonia.Native`（macOS）与 `Avalonia.Win32`（Windows），无冗余跨平台驱动，原生冷启动与小体积打包（macOS `.dmg` ~27 MB，Windows `.zip` ~28 MB）。

---

## 安装使用

前往 [Releases](https://github.com/vm0100/UsageLens/releases) 下载对应平台安装包：

- **macOS（Apple Silicon / arm64）**：下载 `UsageLens-v*-macos-arm64.dmg`，将 `UsageLens.app` 拖入「应用程序」文件夹。如首次打开因本地自签名触发系统拦截，在终端执行：
  ```zsh
  xattr -cr /Applications/UsageLens.app
  ```
- **Windows（x64）**：下载 `UsageLens-v*-win-x64.zip`，解压后直接运行 `UsageLens.exe`。

---

## 工程结构

```text
UsageLens/
├── UsageLens.slnx
├── Directory.Build.props
├── Directory.Packages.props
├── .github/workflows/
│   ├── ci.yml                     # main / PR 自动构建与单元测试
│   └── release.yml                # v* 标签双端 NativeAOT 并行打包与 Release
├── src/
│   ├── UsageLens.Core/            # Protobuf 零分配解码、SQLite WAL 账本、CQRS 与回归算法
│   ├── UsageLens.Desktop/         # 平台无关共享 UI、AtomUI 主题、自定义 Skia 图表与 ViewModel
│   ├── UsageLens.Desktop.MacOS/   # macOS NativeAOT 宿主（AppKit NSStatusItem + .app 打包签名）
│   └── UsageLens.Desktop.Windows/ # Windows NativeAOT 宿主（Win32 TrayIcon + 托盘交互）
└── tests/
    └── UsageLens.Tests/           # 解码、账本、聚合与回归单元测试
```

---

## 本地构建与打包

前置依赖：`.NET 10 SDK`（NativeAOT 发布时 macOS 需 Xcode Command Line Tools，Windows 需 Visual Studio C++ 桌面开发工具集）。

```zsh
dotnet build UsageLens.slnx -c Release
dotnet test UsageLens.slnx -c Release --no-build
```

发布 macOS arm64 NativeAOT `.app`：

```zsh
dotnet publish src/UsageLens.Desktop.MacOS/UsageLens.Desktop.MacOS.csproj -r osx-arm64 -c Release
```

发布 Windows x64 NativeAOT（在 Windows 环境执行）：

```powershell
dotnet publish src/UsageLens.Desktop.Windows/UsageLens.Desktop.Windows.csproj -r win-x64 -c Release
```

---

## 社区文档与开源协议

- 变更记录：[CHANGELOG.md](CHANGELOG.md)
- 贡献指南：[CONTRIBUTING.md](CONTRIBUTING.md)
- 安全与隐私策略：[SECURITY.md](SECURITY.md)
- 第三方许可声明（含 AtomUI LGPL-3.0 合规说明）：[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)
- 开源协议：本项目源代码基于 [MIT License](LICENSE) 发布。
