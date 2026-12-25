# Changelog

本项目变更记录遵循 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/) 与 [语义化版本](https://semver.org/lang/zh-CN/) 规范。

## [1.1.0] - 2026-12-25

### Changed
- **AtomUI 原生 Design Tokens 主题重构**：新增 `UsageLensThemes`（`ThemeConfigBuilder` 全局主题 + `ThemeConfigProvider` 悬浮窗局部覆写），移除手写 `ControlTemplate` 与自研 `CompactDatePicker`，全面迁移至 AtomUI 原生 `Segmented`、`Card`、`Tag`、`Button`、`ListBox`、`ScrollViewer`、`Flyout`、`RangeDateViewer` 与 `ToolTip`。
- **日期范围选择**：用量统计右侧日期筛选升级为紧凑双月范围选择（周日首列、无冗余底部栏与清除叉号），支持单日按小时与多日按天趋势聚合。
- **全端字体统一**：在全局 `DesignToken.FontFamily`、窗口样式、数值指标与全部 Skia 图表中统一使用系统原生字体（macOS `PingFang SC` / Windows `Microsoft YaHei UI`）。
- **低 I/O 增量同步策略**：移除不可靠的 `FileSystemWatcher`，改为 5 分钟轻量 `stat(db + db-wal)` 签名巡检 + 3 分钟界面唤醒节流 + 仅增量写入新增步骤（无实质模型步变动时零写盘）。

### Fixed
- 修复「拥堵雷达」表头随列表滚动的问题，拆分固定表头与独立滚动模型行。
- 修复「月度统计」及全部 6 个图表 `ToolTip` 固定顶部飘位与文字居中问题，改为跟随鼠标指针定位并左对齐。

## [1.0.1] - 2026-12-25

### Added
- 补充 Windows 托盘菜单专属样式（`WindowsTrayMenuStyles.axaml`）与多分辨率应用图标（`AppIcon.ico`）。
- 新增项目 `README.md` 与 4 张 Retina `@2x` 脱敏界面预览图。

### Fixed
- 修复 macOS 状态栏右键菜单在 4 项时误触发顶部滚动箭头与错位留白的问题，改用 AppKit 标准 `NSStatusItem.setMenu:` + `performClick:` 挂载。
- 修复 `MonthlyUsageChart` 在离屏渲染时的 `RoundedRect` 裁剪异常，并优化 12 列底部千万级 Token 紧凑展示间距。
- 优化 `TrendFitScatterChart` 纵轴左侧留白与右对齐刻度，避免与左侧散点重叠。

## [1.0.0] - 2026-12-25

### Added
- 首次发布 UsageLens 纯离线 Antigravity 本地 AI 用量统计与调用明细桌面端（.NET 10 + Avalonia 12 + AtomUI 6）。
- 实现 100% 纯离线只读 Protobuf 零分配解码器、事件驱动增量同步与独立 SQLite WAL 持久化计量账本（`ledger.db`）。
- 提供托盘胶囊悬浮窗与宽屏响应式主面板双形态：包含用量统计（今日/本周/本月/任意自然日、用量趋势、10 通道上下文、模型/会话排行、24h 拥堵雷达、月度统计）与调用明细（按会话轮次时间线、总汇总累计走势与 LOESS + 95% CI + OLS 趋势拟合）。
- 拆分 `UsageLens.Desktop.MacOS`（Apple Silicon arm64）与 `UsageLens.Desktop.Windows`（x64）独立 NativeAOT 宿主工程，并建立 GitHub Actions 自动构建测试与双端 Release 流水线。
