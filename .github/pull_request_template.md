## 变更说明

<!-- 简述本次改动的目的与主要内容 -->

## 验证方式

- [ ] `dotnet build UsageLens.slnx -c Release` 无警告无错误
- [ ] `dotnet test UsageLens.slnx -c Release --no-build` 全部通过
- [ ] 已确认未引入任何网络请求、插件注入或对上游数据的写操作
- [ ] 已确认不破坏 NativeAOT 编译与双端宿主分层边界
