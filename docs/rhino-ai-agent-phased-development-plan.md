# Rhino AI Agent 分阶段开发计划 v2

日期：2026-07-01

状态：执行版计划，用于后续分阶段开发和验收。

## Summary

第一版目标仍是“内部演示版”：在 Windows + Rhino 8 环境里跑通 Rhino 内 AI 浮窗、DeepSeek 模型连接、本地 .NET agent runtime、Rhino MCP Platform 执行链路。

第一版不做公开发布包，不做团队云协作，不做完整建筑知识库，不做 Grasshopper 小电池。先验证一个最小但完整的闭环：

```text
Rhino AI 面板
↓
.NET 本地 agent runtime
↓
DeepSeek API
↓
Rhino MCP Platform
↓
Rhino / Grasshopper
```

## Key Changes

- 第一版模型接口从泛泛的 OpenAI-compatible 收敛为 **DeepSeek 优先**。
- DeepSeek 默认配置：
  - `base_url`: `https://api.deepseek.com`
  - 默认模型：`deepseek-v4-pro`
  - 备选模型：`deepseek-v4-flash`
- 不建议把 `deepseek-chat` / `deepseek-reasoner` 作为第一版默认模型；DeepSeek 官方文档显示它们将在 2026-07-24 废弃。
- 仍保留 OpenAI-compatible 结构，方便后面接 OpenAI、Qwen、Moonshot、OpenRouter、LM Studio。

参考：DeepSeek 官方 API 文档说明兼容 OpenAI/Anthropic API，并给出 `https://api.deepseek.com` 作为 OpenAI 格式 base URL。

[DeepSeek API Docs](https://api-docs.deepseek.com/)

## Pre-Download Checklist

### 安装位置原则

```text
全局环境 = 这台电脑以后都能用的开发工具或运行环境
目标项目文件夹 = Rhino AI Agent 这个项目自己的代码、文档、脚本、UI 资源
```

开发工具装全局，项目产物放项目文件夹，密钥不进项目文件夹。

### 必装

#### .NET 8 SDK x64

当前机器只有 .NET Runtime，没有 SDK；`dotnet --info` 仍显示 `No SDKs were found`。后续开发 Rhino 插件和 .NET runtime 必须用 SDK。

- 下载页：[.NET 8.0 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0)
- 选择：Windows x64 SDK installer。
- 安装位置：全局安装，使用官方安装器默认路径。
- 环境变量：需要让 `dotnet` 进入 PATH；官方安装器通常会自动处理。

#### Microsoft Edge WebView2 Evergreen Runtime x64

WebView2 用来在 Rhino 插件里承载现代聊天 UI。很多 Windows 机器已经预装，但为了减少环境问题，建议提前安装 Evergreen Runtime。

- 下载页：[WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/)
- 选择：Evergreen Standalone Installer x64。
- 安装位置：全局安装，使用官方安装器默认路径。
- 环境变量：不需要手动加入 PATH。

### 推荐装

#### Visual Studio Community 或 Build Tools

不是第一步绝对必须，但能减少 C#/.NET 插件开发和调试问题。

- 下载页：[Visual Studio Downloads](https://visualstudio.microsoft.com/downloads/)
- 如果想少装软件，先装 Build Tools。
- 如果想有图形 IDE，装 Community。
- 安装时选择 `.NET desktop development` 相关工作负载。
- 安装位置：全局安装，使用官方安装器默认路径。
- 环境变量：不建议手动配置，安装器会处理编译工具链。

### 放在目标项目文件夹里的内容

目标项目文件夹指：

`E:\data\BIGDATA\code\rhino_mcp`

适合放这里的内容：

- 产品计划、技术方案、测试说明和演示脚本。
- 后续新建的 Rhino AI Agent 插件源码。
- 后续新建的 .NET runtime 源码。
- WebView2 加载的本地 UI 静态资源。
- 项目专用脚本，例如环境检查脚本、启动脚本、演示脚本。
- 示例 prompt 和验收记录。

不适合放这里的内容：

- `.NET SDK`。
- `WebView2 Runtime`。
- `Visual Studio / Build Tools`。
- Rhino 8 本体。
- Rhino MCP Platform 官方 Yak 包。
- DeepSeek API key 或其他真实密钥。

### 现在不用装

- Node.js：第一版走 .NET 优先，暂不需要。
- Python：第一版不靠 Python 做主 runtime。
- Docker：本地 Rhino 插件不需要。
- Ollama / 本地大模型：第一版先用 DeepSeek API。
- .NET 9 / .NET 10 / .NET 11 Preview：Rhino MCP 当前源码和计划都围绕 .NET 8。

## Phased Steps

### Phase 0：环境基线

任务：

- 安装并验证 `.NET 8 SDK x64`。
- 确认 Rhino 8、Yak、Rhino MCP Platform、router.exe 可用。
- 确认 DeepSeek API key、base URL、模型名可用。
- 确认 WebView2 runtime 可用。

验收标准：

- `dotnet --info` 能看到 SDK。
- Rhino MCP 的 `list_slots` / `spawn_slot` / `list_objects` 链路可用。
- DeepSeek 测试请求成功。

### Phase 1：Rhino 插件壳

任务：

- 新建独立 Rhino 8 插件原型，不改官方 Rhino MCP Platform 源码。
- 插件提供命令打开 AI 面板。
- 面板用 WebView2 承载本地 UI。
- 面板显示 Rhino 版本、当前文件、选择对象数量、runtime 状态。

验收标准：

- Rhino 内能打开/关闭 AI 面板。
- 重复打开和关闭面板不崩溃 Rhino。

### Phase 2：.NET 本地 Agent Runtime

任务：

- 新建 .NET runtime 进程。
- 插件启动或连接 runtime。
- 第一版用本机 HTTP 通讯，先实现：
  - `GET /health`
  - `POST /settings/model`
  - `POST /test/model`
  - `POST /test/rhino`
  - `POST /chat`
- API key 显示时打码。
- 内部演示阶段可本机保存配置，试用版前改成 Windows Credential Manager。

验收标准：

- 面板能连接 runtime。
- 面板能看到健康状态。
- 面板能发起模型测试和 Rhino 测试请求。

### Phase 3：DeepSeek 模型闭环

任务：

- UI 提供 DeepSeek 设置：
  - API key
  - base URL
  - model
- 默认填入 `https://api.deepseek.com`。
- 默认模型用 `deepseek-v4-pro`。
- `Test model` 返回小白可读结果：
  - 连接成功。
  - key 错误。
  - base URL 错误。
  - 模型名错误。
  - 网络失败。

验收标准：

- 用户只填 DeepSeek key，即可在 Rhino 面板里完成模型测试。

### Phase 4：Rhino MCP 连接闭环

任务：

- runtime 自动定位 Rhino MCP router。
- 优先使用 Yak 官方安装目录。
- 找不到时提示用户选择 `rhino-mcp-router.exe`。
- 接入最小 Rhino MCP 工具：
  - `list_slots`
  - `spawn_slot version=8`
  - `list_objects`
  - 创建测试对象的工具或 `run_python`
- UI 提供 `Test Rhino` 按钮。

验收标准：

- 不打开 Codex / Claude / Cursor，只在 Rhino 面板里能测试 Rhino MCP。
- Rhino 面板能通过 Rhino MCP 创建或读取测试对象。

### Phase 5：第一条 AI 建模链路

任务：

- 用户输入：“创建一个 10m x 6m x 3m 的盒子，命名为 TestBox。”
- DeepSeek 生成结构化操作计划。
- UI 显示确认：“将创建 1 个盒子，不会删除现有对象。”
- runtime 调 Rhino MCP 执行。
- UI 返回对象名称、尺寸、图层和执行结果。

验收标准：

- 完成“自然语言 -> DeepSeek -> runtime -> Rhino MCP -> Rhino 对象”的闭环。

### Phase 6：内部演示打磨

任务：

- 增加操作日志。
- 增加停止按钮。
- 增加 runtime 掉线重连。
- 增加 router 找不到时的引导。
- 准备 5 个固定演示 prompt：
  - 创建盒子。
  - 创建展厅体量。
  - 整理图层。
  - 修改材质。
  - 读取当前对象并总结模型。

验收标准：

- 可以演示 10 分钟。
- 演示过程中不需要打开终端。
- 演示过程中不需要手写配置。
- 演示过程中不需要解释 MCP。

## Assumptions

- 第一版只做 Windows + Rhino 8。
- 第一版只做内部演示，不做公开安装包。
- 第一版模型服务 DeepSeek 优先。
- 第一版 runtime 采用 .NET。
- 第一版复用 Rhino MCP Platform，不重写 Rhino 执行协议。
- 第一版不做 Grasshopper 小电池。
- 第一版不做建筑专业知识库。

## Open Items

- 用户第 4 条需求尚未补充；当前计划暂按“无额外要求”处理。
- `.NET 8 SDK x64` 已通过官方安装器全局安装到 `C:\Program Files\dotnet\sdk\8.0.422`。
- WebView2 Runtime 已存在：`C:\Program Files (x86)\Microsoft\EdgeWebView\Application\149.0.4022.98\msedgewebview2.exe`。
- Rhino 8 已确认存在：`D:\Program Files\Rhino 8\System\Rhino.exe`。
- Rhino MCP router 已确认存在：`C:\Users\HP\AppData\Roaming\McNeel\Rhinoceros\packages\8.0\Rhino-MCP-Platform\0.1.5\router\win-x64\rhino-mcp-router.exe`。
- Rhino MCP 已通过工具验证：`list_slots` 初始为空，`spawn_slot version=8` 成功启动 slot `aardvark`，`list_objects` 返回当前文档对象数 `0`。
- 当前环境变量中未发现 `DEEPSEEK_API_KEY` / `DEEPSEEK_KEY` / `OPENAI_API_KEY`；后续测试 DeepSeek 需要用户提供或临时设置 key，不能写入项目文件。
- 在沙盒会话里运行 `dotnet new` / `dotnet build` 会尝试写入 `C:\Users\HP\.templateengine` 或 `C:\Users\HP\.dotnet`，可能需要提权或用户会话初始化后再跑；`dotnet --list-sdks` 和 `dotnet --version` 已能确认 SDK 可见。
- 已创建内部演示原型目录：`E:\data\BIGDATA\code\rhino_mcp\rhino-ai-agent`。
- `.NET runtime` 骨架已创建并构建成功；`GET /health` 已验证返回 `status: ok`。
- Rhino 插件占位项目已创建并构建成功，产物为 `rhino-ai-agent\src\RhinoAiAgent.Plugin\bin\Debug\net8.0-windows\RhinoAiAgent.rhp`。
- 插件已加入最小 Windows Forms + WebView2 浮窗源码和本地 `wwwroot/index.html`，构建成功。
- 面板 UI 已接入本地 runtime：轮询 `/health`，`Test Model` 调 `/test/model`，`发送` 调 `/chat`。
- runtime 已实现 DeepSeek/OpenAI-compatible 的最小 `/test/model` 与 `/chat` 调用；未填 key 时会返回小白可读提示。
- runtime 已新增 `/plan` 接口，用于让 DeepSeek 先生成可确认的 JSON 操作计划；未填 key 时会返回小白可读提示。
- runtime 尚未持久化 API key，当前只接受面板请求里的临时 key，符合“密钥不进项目文件夹”的原则。
- 完整解决方案 `RhinoAiAgent.sln` 已可成功构建。
- 使用 Rhino MCP 的 `_PluginManager _Load` 交互式命令加载 `.rhp` 会卡在 Rhino 命令等待状态；自动化验证不再使用该方式。后续应改为手动拖入 `.rhp`、Yak 打包安装，或使用非交互插件加载路径验证。
- DeepSeek 模型名需要在实际测试时再次确认；如果 `deepseek-v4-pro` 或 `deepseek-v4-flash` 不可用，应切换到 DeepSeek 当前可用模型，同时保留 OpenAI-compatible 接口设计。
