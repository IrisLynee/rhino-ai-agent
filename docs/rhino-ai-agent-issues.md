# Rhino AI Agent 阶段性问题清单

日期：2026-07-01

这个文件记录开发中先不阻塞主线的问题。原则：先保证阶段推进，问题集中到阶段节点解决。

## P0：会阻塞演示的问题

### 插件加载后没有明显入口

- 现象：`.rhp` 加载成功后，Rhino 不会自动弹出界面，用户容易误以为插件没有工作。
- 当前处理：插件加载时会在 Rhino 命令行提示 `AIAssistantPanel`；运行该命令会打开浮动 WebView2 面板。
- 下一步：如果演示仍觉得入口不够清楚，再考虑插件加载后自动打开一次面板，或打包成 Yak 后加入菜单/工具栏入口。

## P1：不阻塞当前原型的问题

### DeepSeek 模型名需要实际确认

- 现象：计划默认 `deepseek-v4-pro`，备选 `deepseek-v4-flash`。
- 当前处理：runtime 支持用户在面板里改模型名。
- 下一步：等用户提供 key 后实际测试可用模型。

### API key 暂不持久化

- 现象：当前 key 只从 UI 请求传给 runtime，不写文件。
- 当前处理：符合内部演示阶段要求。
- 下一步：试用版前接 Windows Credential Manager。

### WebView2 面板还不是 Rhino 原生停靠 Panel

- 现象：当前是 Windows Forms 浮窗，不是 Rhino dockable panel。
- 当前处理：满足内部演示版“浮动对话框”目标。
- 下一步：稳定后再评估 Rhino Panels / Eto / dockable 方案。

## 已解决

- `.NET 8 SDK x64` 已安装并可见。
- WebView2 Runtime 已存在。
- Rhino MCP 官方 router 已存在。
- runtime `/health` 已验证。
- runtime `/test/model`、`/chat`、`/plan` 的无 key 提示已验证。
- runtime 已改为引用官方 `ModelContextProtocol.Core` C# client，通过 `StdioClientTransport` 调官方 Rhino MCP router。
- `rhino-mcp-router.exe` 弹窗报 `0xe0434352` 的原因已定位：当前 Codex 调试进程对 `%LOCALAPPDATA%\McNeel\rhino-mcp\state.db` 没有写权限，router 写 SQLite 状态库失败。
- runtime 已增加保护：默认仍使用官方 router 状态目录；只有默认目录不可写时，才临时设置 `RHINO_MCP_HOME` 到可写目录。
- runtime `/test/rhino` 已验证成功，返回 `list_slots`。
- 插件项目和 runtime 项目均可构建。
