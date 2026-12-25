# 安全与隐私策略

## 隐私与安全边界

UsageLens 的设计前提是**零网络、零侵入、纯本地只读**：

- 不发起任何出站/入站网络连接。
- 不读取、上传或持久化任何 API 密钥、账户凭证或原始聊天正文。
- 不修改 Antigravity 客户端代码、配置或运行进程。

## 漏洞与隐私问题报告

如果你发现以下问题：

- 意外的网络访问或外连行为；
- 意外修改上游 `~/.gemini/antigravity*` 文件的风险；
- 本地账本或构建产物泄露敏感信息；
- 任意代码执行、路径穿越等安全隐患；

请通过以下方式负责任地反馈：

1. 优先在 GitHub 仓库的 **Security → Advisories → Report a vulnerability** 提交私密报告（推荐）；
2. 如仅为一般功能性/兼容性缺陷，直接提交 [Bug Report](https://github.com/vm0100/UsageLens/issues/new?template=bug_report.yml)。

维护者会在收到报告后尽快确认影响范围并发布修复版本。
