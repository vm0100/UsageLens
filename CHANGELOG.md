# Changelog

本项目变更记录遵循 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/) 与 [语义化版本](https://semver.org/lang/zh-CN/) 规范。

## [1.2.2] - 2026-12-29

### Fixed
- **修复 macOS 状态栏右键退出进程残留**：将 `NSStatusBarButton` 事件监听由 `MouseDown` 改为 `LeftMouseUp | RightMouseUp`，并将菜单弹窗延后到 `Dispatcher.UIThread` 主循环下一拍执行，彻底避免 `performClick:` 在 `NSControlTrackMouse` 跟踪循环内吞掉 `RightMouseUp` 导致主线程卡死、退出回调无法调度。
- **全退出链路加固与桥接精简**：`MacStatusBarController` 增加 `_isMenuOpen` 重入守卫、释放前先解绑 `target/action/menu` 并合并 `CreateNSImage` 复用；`App.ShutdownApp` 增加幂等守卫；`TrayPopoverWindow` 关窗解绑 `Deactivated`；`AntigravitySyncJob.Dispose` 避免与后台同步竞态释放信号量；Windows 托盘菜单退出改由 `Dispatcher.UIThread.Post` 派发。

## [1.2.1] - 2026-12-29

### Changed
- **全仓依赖升级至最新稳定版**：升级 `Avalonia*`（`12.2.2`）、`AtomUI*`（`6.4.1`，消除 NativeAOT ILC 警告并适配 `DateTimeRange` / `IsMotionEnabled` / `IsClearButtonEnabled`）、`ReactiveUI`（`28.1.0`）与 `ReactiveUI.Avalonia*`（`12.1.9`）、`Microsoft.Data.Sqlite` & `Microsoft.Extensions.DependencyInjection`（`11.0.1`）、`SQLitePCLRaw.bundle_e_sqlite3`（`3.0.5` / SQLite `3.53.4`）。
- **测试平台与 CI/CD 优化**：`xunit.v3` 升级至 `4.0.4` 并启用 .NET 10 原生 `Microsoft.Testing.Platform` runner（`global.json`）；GitHub Actions 升级至 `actions/checkout@v7` 与 `actions/setup-dotnet@v6`；Release 流水线改为 Draft Release 直传产物（零 Actions Artifact 占用）。

## [1.2.0] - 2026-12-29

### Changed
- **纯解码输出速度中位数口径**：全链路切换为扣掉首字等待（TTFT）后的单步纯解码速度（`output / (duration - ttft)`），自动过滤上下文压缩步、短窗憋包突发与异常极值，并以中位数汇总展示。
- **账本 Schema v2 与索引全面优化**：通过 `PRAGMA user_version = 2` 自动无感迁移旧库，升级联合索引 `idx_model_steps_created_step(created_ticks, step_index)`、写侧预聚合 `conversations` 会话级指标、一次性回填历史解码速度；消除 `OR NULL` 参数导致的索引失效，`QueryAvailableYears` 改为双标量子查询 B-Tree 首尾跳查。
- **托盘与月度流式轻查询**：托盘悬浮窗走独立 `GetSummary` 轻量专线（不再构造完整趋势/排行/拥堵雷达），月度统计直接流式消费 `SqliteDataReader`，零中间大对象分配。
- **存储模块按职责拆分**：拆分为 `LedgerModels`、`LedgerSchemaMigrator`、`UsageLedgerStore` 与 `UsageLedgerStore.Queries`，并统一收口 `IsValidTtftSample` 校验口径。
- **桌面端交互与图表缓存优化**：拆分统计页排行切换与调用明细多维查询订阅（搜索 180ms 防抖、正序/倒序原地反转、指标切换复用缓存、修复会话列表重建二次加载轨迹）；为全部 5 个 Skia 图表增加静态 `StreamGeometry` 与 `FormattedText` 缓存。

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
