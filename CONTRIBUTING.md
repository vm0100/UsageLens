# 贡献指南

欢迎为 UsageLens 提交 Issue 与 Pull Request！在开始贡献之前，请先了解本项目的核心约束与开发规范。

## 核心红线（不可违背）

1. **100% 纯离线只读**：禁止引入任何网络请求、遥测上报、本机 `language_server` 连接、客户端插件/文件修改或进程注入逻辑。
2. **只写自有账本**：对 `~/.gemini/antigravity*` 一律保持只读连接（`Mode=ReadOnly;Cache=Private;Pooling=false`）；写入仅允许落在 UsageLens 自有数据目录的 `ledger.db`，且不落盘敏感原始对话文本或工具入参。
3. **NativeAOT 友好**：避免引入运行期反射、动态代码生成或与修剪不兼容的依赖；所有新增类型与序列化路径必须通过 Release AOT 构建校验。
4. **分层整洁**：
   - `UsageLens.Core`：纯业务、解码、账本与算法，不依赖任何 UI 框架。
   - `UsageLens.Desktop`：平台无关共享 UI，禁止直接引用 `Avalonia.Desktop`、`Avalonia.Native` 或 `Avalonia.Win32`。
   - `UsageLens.Desktop.MacOS` / `UsageLens.Desktop.Windows`：极薄平台宿主与托盘原生桥接。

## 本地开发与验证

前置环境：`.NET 10 SDK`。

```bash
dotnet build UsageLens.slnx -c Release
dotnet test UsageLens.slnx -c Release --no-build
```

运行桌面端调试：

- macOS：`dotnet run --project src/UsageLens.Desktop.MacOS/UsageLens.Desktop.MacOS.csproj`
- Windows：`dotnet run --project src/UsageLens.Desktop.Windows/UsageLens.Desktop.Windows.csproj`

## 提交规范

- 遵循 Conventional Commits（如 `feat:`、`fix:`、`perf:`、`refactor:`、`docs:`、`ci:`）。
- 每个 PR 聚焦单一主题；修改核心解码、聚合或账本逻辑时请补充对应单元测试。
- 请勿提交个人路径、真实会话截图或本地 `ledger.db` 文件。
