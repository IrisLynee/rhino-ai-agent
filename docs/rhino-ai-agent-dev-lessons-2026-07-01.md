# Rhino AI Agent 开发困难与经验总结

日期：2026-07-01

本文记录 Rhino AI Agent 内部演示版开发过程中遇到的主要困难、原因判断、解决方式和后续经验。它也可作为下一轮继续开发时的上下文压缩摘要。

## 当前目标

第一版目标是跑通一条内部演示链路：

- Rhino 8 内加载一个 AI 浮动面板。
- 面板里填写 DeepSeek API key、base URL、model。
- 本地 .NET runtime 接收 UI 请求。
- runtime 调用 DeepSeek 和官方 Rhino MCP Platform。
- Rhino MCP router 负责连接或控制 Rhino。

当前原型目录：

```text
E:\data\BIGDATA\code\rhino_mcp\rhino-ai-agent
```

关键输出：

```text
E:\data\BIGDATA\code\rhino_mcp\rhino-ai-agent\src\RhinoAiAgent.Plugin\bin\Debug\net8.0-windows\RhinoAiAgent.rhp
```

## 已验证环境

- Rhino 8 安装位置：`D:\Program Files\Rhino 8`
- 官方 Rhino MCP router：

```text
C:\Users\HP\AppData\Roaming\McNeel\Rhinoceros\packages\8.0\Rhino-MCP-Platform\0.1.5\router\win-x64\rhino-mcp-router.exe
```

- `.NET 8 SDK x64` 已安装，项目可以 `dotnet build`。
- WebView2 Runtime 已安装。
- Rhino MCP 官方 Yak 包可用。

## 主要困难与经验

### 1. Rhino 更新不等于有 .NET SDK

现象：Rhino 更新后，`dotnet build` 仍提示 `No .NET SDKs were found`。

原因：Rhino 自带或依赖的是运行时环境，不等于源码构建需要的 `.NET SDK`。

经验：

- 运行已有程序需要 Runtime。
- 编译 C# 项目需要 SDK。
- 开发 Rhino 插件、本地 runtime、修改源码时必须安装 `.NET 8 SDK x64`。

### 2. 官方 Yak 包优先，不要一开始改源码

现象：一开始容易想改官方 Rhino MCP 源码来修路径。

原因：官方 Yak 包已经提供了可用 router 和插件，源码构建会引入 SDK、包版本、打包、安装等额外问题。

经验：

- 第一优先级：Yak 安装 `Rhino-MCP-Platform`。
- 第二优先级：找到官方 `rhino-mcp-router.exe` 并配置。
- 只有 Yak 路线无果，或确实需要修改官方行为时，再进入源码构建。

### 3. Rhino 非 C 盘安装会影响官方 router 自动发现

现象：Rhino 安装在 `D:\Program Files\Rhino 8`，官方 router 可能报 `rhino_not_installed`。

原因：部分官方 router 逻辑或依赖路径会假设 Rhino 在标准位置。

经验：

- 先查注册表和真实 `Rhino.exe`。
- 不要误判为 Rhino 未安装。
- 必要时用目录联接让官方路径可用：

```text
C:\Program Files\Rhino 8 -> D:\Program Files\Rhino 8
```

### 4. `.rhp` 加载成功不等于界面会自动出现

现象：用户加载 `.rhp` 后，没有看到交互界面。

原因：Rhino 插件加载只是注册命令；当前原型需要用户运行命令。

经验：

- 加载插件后，在 Rhino 命令行输入：

```text
AIAssistantPanel
```

- 插件 `OnLoad` 里应该打印明确提示。
- 后续做产品化时，应加菜单、工具栏、Yak 安装入口，减少用户记命令。

### 5. WebView2 空白不一定是 runtime 问题

现象：浮动窗口打开了，但里面空白。

实际原因有两个：

- HTML 文件曾经出现乱码和损坏标签，导致页面无法正常渲染。
- 插件一开始用 `AppContext.BaseDirectory` 找 UI 文件，在 Rhino 插件环境中可能指向错误目录。

解决：

- 重写干净的 `wwwroot/index.html`。
- 用插件程序集所在目录加载：

```text
<rhp 输出目录>\wwwroot\index.html
```

经验：

- Rhino 插件里找资源文件，不要默认相信 `AppContext.BaseDirectory`。
- 面板里要有可见 fallback 文本，不能失败后只给空白窗口。

### 6. WebView2 版本必须和 Rhino 进程兼容

现象：面板显示：

```text
Method not found:
Microsoft.Web.WebView2.Core.CoreWebView2Profile.add_Deleted(...)
```

原因：Rhino 8 进程中已经加载了自己的 WebView2 DLL。Rhino 8 当前自带版本是：

```text
Microsoft.Web.WebView2 1.0.1938.49
```

而原型最初引用的是：

```text
Microsoft.Web.WebView2 1.0.2739.15
```

新版 `WinForms.dll` 调用了旧版 `Core.dll` 没有的方法，因此报 `Method not found`。

解决：

- 将插件项目 WebView2 NuGet 版本降到 Rhino 同款：

```xml
<PackageReference Include="Microsoft.Web.WebView2" Version="1.0.1938.49" />
```

- 加上依赖复制：

```xml
<CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>
```

经验：

- Rhino 插件不是普通桌面应用，宿主进程已经加载的 DLL 会影响插件。
- 遇到 `Method not found`，优先查宿主进程自带 DLL 版本。
- 修改 WebView2 版本后，必须完全重启 Rhino，不能只关面板。

### 7. runtime 调 router 应使用官方 MCP C# SDK

现象：手写 stdio MCP framing 容易卡在 initialize、读取响应或超时。

解决：

- runtime 改为引用：

```xml
<PackageReference Include="ModelContextProtocol.Core" Version="1.2.0" />
```

- 使用：

```text
StdioClientTransport
McpClient.CreateAsync(...)
client.CallToolAsync(...)
```

经验：

- MCP stdio 协议细节不该手写太多。
- 直接复用官方 C# SDK 更稳，也更容易后续扩展工具调用。

### 8. router 崩溃 `0xe0434352` 的真实原因是 SQLite 状态库不可写

现象：Windows 弹窗：

```text
rhino-mcp-router.exe - 应用程序错误
未知的软件异常 (0xe0434352)
```

进一步抓到 stderr：

```text
SQLite Error 8: attempt to write a readonly database
```

原因：官方 router 默认写状态库：

```text
%LOCALAPPDATA%\McNeel\rhino-mcp\state.db
```

当前 Codex 调试进程对这个目录只有读权限，导致 router 初始化时崩溃。

解决：

- runtime 启动 router 前检测默认状态目录是否可写。
- 如果不可写，临时设置：

```text
RHINO_MCP_HOME=<可写临时目录>
```

经验：

- `0xe0434352` 是 .NET 未处理异常外壳，必须抓 stderr 或事件日志看真实错误。
- router 的 `state.db` 是运行时状态，不是用户模型文件。
- 调试环境权限和用户正常运行权限可能不同。

### 9. Rhino 插件改 DLL 后必须重启 Rhino

现象：改完代码重新 build 后，用户仍看到旧错误。

原因：Rhino 进程已经加载了旧 `.rhp` 和旧依赖 DLL，无法像网页那样自动热更新。

经验：

每次改这些内容后，必须完全退出 Rhino 再重新打开：

- `.rhp` 插件代码
- WebView2 依赖版本
- RhinoCommon 依赖
- 任何已被 Rhino 进程加载的 DLL

只改 `wwwroot/index.html` 时，理论上可以重开面板，但为了避免缓存，开发阶段仍建议重启 Rhino。

### 10. API key 当前只在 UI 里临时填写

现状：

- DeepSeek key 在面板 `API Key` 输入框里填。
- key 不写入 repo。
- runtime 只在请求中使用。

经验：

- 内部演示阶段这样足够。
- 试用版或产品化前，应改用 Windows Credential Manager。
- 不要把真实 key 写进 Markdown、截图、配置文件或 git 仓库。

## 当前已完成

- 创建 `rhino-ai-agent` 原型。
- 创建 .NET runtime。
- 创建 Rhino 插件 `.rhp`。
- 创建 WinForms + WebView2 浮动面板。
- UI 支持 DeepSeek base URL、model、API key。
- runtime 支持：

```text
GET  /health
POST /settings/model
POST /test/model
POST /test/rhino
POST /chat
POST /plan
```

- `/test/rhino` 已通过官方 MCP C# client 调用官方 Rhino MCP router。
- 已修复 router SQLite 只读崩溃。
- 已修复 WebView2 HTML 空白问题。
- 已修复 WebView2 DLL 版本冲突。

## 当前仍需继续验证

下一轮优先验证：

1. 完全重启 Rhino。
2. 加载最新 `.rhp`。
3. 运行：

```text
AIAssistantPanel
```

4. 确认面板出现以下控件：

```text
Base URL
Model
API Key
Test Model
Test Rhino
Make Plan
Send
```

5. 点击 `Test Rhino`。
6. 输入 DeepSeek API key 后点击 `Test Model`。
7. 测试 `/chat` 和 `/plan`。

## Phase 2 runtime 测试记录（2026-07-03）

### 11. 后端 runtime 当前状态

当前 runtime 已经进入第二阶段的 MCP tool-calling agent 形态，不再只是让模型输出静态 JSON 计划。

本轮后端读取到的关键状态：

```text
status: ok
service: RhinoAiAgent.Runtime
version: 1.0.0.0
buildMarker: phase2-no-create-box-template-v2
canExecute: true
executionMode: mcp-tool-agent
supportsCancel: true
isExecuting: false
slotStatus: connected: armadillo
toolCount: 29
routerPath: C:\Users\HP\AppData\Roaming\McNeel\Rhinoceros\packages\8.0\Rhino-MCP-Platform\0.1.5\router\win-x64\rhino-mcp-router.exe
```

当前已经能从官方 Rhino MCP router 读取真实工具列表，并在 `/health`、`/tools`、UI 诊断区里展示。可用工具覆盖文档/slot、Rhino 基础操作、视口、Python/C# 脚本、Grasshopper 1 批量图操作等 29 个工具。

已确认可用的核心链路：

- `list_objects` 能读取当前 Rhino 文档对象。
- `get_viewport_image` 能返回视口图像与场景 metadata。
- `run_python` 能完成多对象创建、图层整理、批量阵列等 Rhino 内部操作。
- 第二阶段已移除旧的 `create_box` 本地模板，避免复杂任务被错误压缩成“只创建一个盒子”。
- `/cancel` 已作为 agent loop 中止入口保留。

### 12. 本轮建模测试结论

测试中已验证多对象创建能力开始恢复：

- “创建 10 个台阶”经过一次修正后可通过 `run_python` 完成。
- “创建 12 根柱子，3x4 排列”可通过 `run_python` 批量完成。
- “建 6 个 6x6x6 的立方体，排列成 2x3 的矩阵”最终能在 Rhino 文档中得到 6 个 Brep，并可被 `list_objects` 验证。

同时暴露出几个稳定性问题：

- 模型有时会尝试 `import rhino3dm`，但 Rhino MCP 的脚本运行环境不是离线 `rhino3dm`，而是 Rhino 内部 Python，应使用 `Rhino.Geometry`、`Rhino.DocObjects` 和 `__rhino_doc__`。
- `get_viewport_image` 曾因参数传成数组而失败，说明需要把简单向量 `[x,y,z]` 自动转换为 schema 需要的 `{x,y,z}` 对象。
- `run_command` 对中文 Rhino 命令、交互式命令和连续参数不稳定，例如缩放时把 `2` 当成未知命令。
- `run_python` 第一次失败后模型能修正，但 6 步循环上限有时会导致“任务已经完成但最终回复停在 Stopped after 6 tool-calling steps”。
- 新建对象可能没有命名、仍在默认图层，后续需要统一对象命名、图层、验证输出。
- Rhino MCP 工具返回内容有时是 JSON，有时是纯文本或包在 MCP content text 里，runtime 需要更宽容的解析与摘要。

### 13. skill 与第三方 Rhino MCP 的可借鉴点

第三方 `jingcheng-chen/rhinomcp` 不是一个可以直接复制大量 `run_python` 模板的仓库。它的 Python 部分主要是 MCP tool wrapper，真正执行 Rhino 操作的部分仍然在 Rhino 侧插件/接口里。

它更值得借鉴的是工具抽象方式：

- `create_objects`：把创建多个对象作为一类高层工具，而不是只暴露单个盒子。
- `modify_objects`：把移动、旋转、缩放、删除等编辑操作收敛到稳定工具。
- `select_objects`：让选择逻辑独立出来，避免每个脚本自己处理对象查询。
- `update_object_attributes`：把改名、改图层、改材质等属性编辑变成稳定入口。
- `measure_objects` / `analyze_objects`：把测量、分析、验证作为建模后的反馈工具。
- Grasshopper 批量图工具：适合后续把参数化建模从自由 Python 扩展到可视化图生成。

产品方向应继续使用 McNeel 官方 Rhino-MCP-Platform 作为底座，吸收第三方项目的工具 schema 和任务分层思想，在我们 runtime 中实现“稳定操作层”。这样比直接替换官方底座更稳，因为官方 router 已经解决了 Rhino 8、slot、Yak 包、视口、Grasshopper 等基础连接问题。

可以把官方 `cc-plugin` 里的 agent 思路整理成内部 skills：

- `rhino-modeller`：负责创建几何、阵列、布尔、基础造型。
- `rhino-inspector`：负责读取对象、视口、bounding box、数量、单位、错误诊断。
- `rhino-organizer`：负责命名、图层、材质、选择集、对象清理。
- `rhino-drafter`：负责尺寸、标注、出图和文档化。

这些 skills 不一定一开始做成外部可安装 Codex skill，更适合先内置为 runtime 的 prompt/workflow 配置：模型接到任务后先判断任务类型，再选择稳定模板或官方 MCP tool。

### 14. Rhino Python 模板优化方向

Python 模板不是替代 Rhino 原生命令，而是在 AI 场景下把常见高频操作包装成“可预测、可验证、可重试”的稳定动作。

模板编写约束：

- 使用 `__rhino_doc__` 作为当前 Rhino 文档入口。
- 使用 `Rhino.Geometry`、`Rhino.DocObjects`、`System.Guid` 等 RhinoCommon API。
- 不使用 `rhino3dm`，因为它主要用于离线读写 3dm 文件，不适合当前 Rhino 内部执行环境。
- 不使用 `scriptcontext.doc` 作为主要入口，减少运行上下文差异。
- 不读取本机文件，不访问网络，不读取环境变量，不启动进程。
- 脚本结果统一用 stdout 输出 JSON，至少包含 `ok`、`created/modified/selected`、`ids`、`count`、`bbox`、`warnings`。

建议优先增加的模板：

- `create_objects_batch`：一次创建多个盒子、圆柱、球、曲线、面，并返回对象 id。
- `create_objects_grid`：创建矩阵、线性阵列、圆形阵列，解决“6 个立方体只建 1 个”的问题。
- `scale_selected`：按选择集缩放，支持基点、中心点、比例。
- `rotate_selected`：按选择集旋转，支持角度、轴、中心点。
- `move_selected`：按向量移动选择集。
- `rename_objects`：按 id、当前选择、名称匹配批量改名。
- `set_object_layer`：创建/复用图层并移动对象。
- `select_by_name`：按名称、类型、图层选择对象。
- `verify_objects`：读取数量、类型、图层、名称、bounding box，作为执行后验证。

调度策略：

- 创建、移动、旋转、缩放、改名、改图层、列表查询优先走稳定模板。
- 复杂曲面、布尔、参数化构造再让模型自由生成 `run_python`。
- 自由脚本失败一次后，把错误和当前对象状态回灌给模型，只允许修正一次再重试。
- 高风险文件/网络/环境/进程能力继续拦截，并尽量从模型可见工具列表中隐藏，不只是在执行阶段报错。

下一步 runtime 优化重点：

- 在模型工具列表里隐藏 `open_doc`、`save_doc`、`close_doc`、`close_slot` 等高风险工具。
- 对 viewport/camera 等工具增加参数自动修正，例如 `[0,0,0]` 转 `{x:0,y:0,z:0}`。
- 增加 Rhino MCP 返回值解析容错，兼容 MCP content text、JSON 字符串、纯文本错误。
- 工具执行后强制走 `list_objects` 或 bbox 验证，必要时再取 viewport snapshot。
- 把“任务已经完成但达到 6 步上限”的情况识别为成功完成，而不是只返回停止信息。

## 下阶段建议

### Phase A：把演示链路跑稳

- 确认面板在 Rhino 里稳定显示。
- 确认 `Test Rhino` 稳定通过。
- 确认 DeepSeek key 填入后 `Test Model` 通过。

### Phase B：做第一条自然语言建模闭环

目标 prompt：

```text
创建一个 10m x 6m x 3m 的盒子，命名为 TestBox。
```

链路：

```text
用户输入 -> DeepSeek 生成操作计划 -> UI 展示确认 -> runtime 调 Rhino MCP -> Rhino 创建对象
```

### Phase C：减少用户安装负担

- 做 Yak 打包或安装器。
- 加 Rhino 菜单/工具栏入口。
- key 存 Windows Credential Manager。
- router 路径和状态目录自动诊断。

## 上下文压缩摘要

当前项目位置：

```text
E:\data\BIGDATA\code\rhino_mcp\rhino-ai-agent
```

最新插件：

```text
E:\data\BIGDATA\code\rhino_mcp\rhino-ai-agent\src\RhinoAiAgent.Plugin\bin\Debug\net8.0-windows\RhinoAiAgent.rhp
```

最新重要修改：

- `src/RhinoAiAgent.Plugin/RhinoAiAgent.Plugin.csproj`
  - WebView2 降到 `1.0.1938.49`
  - 增加 `CopyLocalLockFileAssemblies`
- `src/RhinoAiAgent.Plugin/AiAssistantPanelForm.cs`
  - 从 `.rhp` 所在目录加载 `wwwroot/index.html`
  - 增加 UI 加载失败 fallback
- `src/RhinoAiAgent.Plugin/wwwroot/index.html`
  - 已重写为干净可交互页面
- `src/RhinoAiAgent.Runtime/Program.cs`
  - 使用官方 `ModelContextProtocol.Core`
  - `/test/rhino` 调用官方 router
  - 检测 router 状态目录是否可写，不可写时设置临时 `RHINO_MCP_HOME`

最新构建状态：

```text
dotnet build RhinoAiAgent.sln
```

已通过。仅有 NuGet 漏洞数据联网警告，不影响运行。

用户下一步：

```text
完全退出 Rhino -> 重新打开 Rhino -> 加载最新 RhinoAiAgent.rhp -> 运行 AIAssistantPanel
```

如果仍报错，优先检查：

1. Rhino 是否真的完全重启。
2. 输出目录 WebView2 DLL 是否都是 `1.0.1938.49`。
3. Rhino 命令行里插件打印的 UI 文件路径。
4. 面板 fallback 文本。
5. runtime `/health` 和 `/test/rhino`。
