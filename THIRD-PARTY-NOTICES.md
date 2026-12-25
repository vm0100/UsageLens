# Third-Party Notices

UsageLens 本身源代码采用 [MIT License](LICENSE) 发布。本项目引用了以下开源组件，各自保留其原有版权与许可协议：

| 组件 | 版本 | 协议 | 项目地址 |
| :--- | :--- | :--- | :--- |
| [Avalonia](https://github.com/AvaloniaUI/Avalonia) | 12.1.6 | MIT | https://github.com/AvaloniaUI/Avalonia |
| [AtomUI](https://github.com/chinware/atomui) | 6.3.0 | **LGPL-3.0** | https://github.com/chinware/atomui |
| [ReactiveUI](https://github.com/reactiveui/ReactiveUI) | 26.0.1 | MIT | https://github.com/reactiveui/ReactiveUI |
| [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | 10.0.10 | MIT | https://github.com/dotnet/efcore |
| [Microsoft.Extensions.DependencyInjection](https://github.com/dotnet/runtime) | 10.0.10 | MIT | https://github.com/dotnet/runtime |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) | 2.1.14 | Apache-2.0 | https://github.com/ericsink/SQLitePCL.raw |
| [xUnit.net](https://github.com/xunit/xunit)（仅测试） | 3.2.2 | Apache-2.0 | https://github.com/xunit/xunit |

## LGPL-3.0 合规说明（AtomUI + NativeAOT）

- AtomUI 遵循 [GNU Lesser General Public License v3.0 (LGPL-3.0)](https://www.gnu.org/licenses/lgpl-3.0.html)。
- UsageLens 发布的预编译包采用 .NET NativeAOT 静态链接构建；本项目完整源代码、依赖配置与 CI/CD 构建脚本均在本仓库公开发布，任何用户均可自由替换或升级 AtomUI 版本并自行重新编译链接，以满足 LGPL-3.0 第 4 条要求。
- 若你基于本项目二次分发修改后的二进制包，请同样保留上述版权声明与 LGPL-3.0 合规义务。

## 设计致谢

UsageLens 的核心统计指标与交互体验参考了以下优秀项目的思路，全部代码均从零独立实现：

- [Antigravity Usage Monitor](https://github.com/yuhuan-dev/antigravity-usage-monitor)
- Magpie
