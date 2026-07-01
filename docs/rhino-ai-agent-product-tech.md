# Rhino AI Agent 产品与技术构想文档

日期：2026-07-01

状态：讨论稿，用于产品方向检查，不是开发排期。

## 1. 一句话定义

做一个面向 Rhino / Grasshopper 用户的本地 AI 助手：用户在 Rhino 上方或侧边看到一个浮动对话框，填入自己的 `API key`、`base URL`、`model` 后，就能用自然语言让 AI 查看、创建、修改 Rhino 几何和 Grasshopper 定义。

这个产品不让建筑师理解 MCP、终端、配置文件、router、SDK、源码构建，而是把这些东西包装在一个“能看见、能点、能确认、能回退”的 Rhino 插件体验里。

## 2. 目标用户

### 2.1 核心用户

- 建筑师、建筑学生、参数化设计师、空间设计师。
- 会用 Rhino / Grasshopper，但不会本地部署 AI shell。
- 愿意填写模型服务的 `API key` 和 `base URL`，但不想配置 MCP、环境变量、命令行路径。
- 需要 AI 帮忙完成建模辅助、方案草模、Grasshopper 脚本、几何检查、图层整理、批量修改等工作。

### 2.2 非核心用户

- 已经熟练使用 Codex、Claude Code、Cursor、Cline 的开发者用户。
- 完全不愿提供任何模型 API key 的用户。
- 希望 AI 独立完成完整建筑设计决策并承担专业责任的用户。

## 3. 用户痛点

### 3.1 当前 Rhino MCP 的问题

Rhino MCP Platform 已经提供了很重要的执行层：AI agent 可以通过 MCP 控制 Rhino 和 Grasshopper。但对普通建筑师来说，现有方式仍然偏工程化：

- 需要知道哪个 AI 客户端支持 MCP。
- 需要安装 Rhino MCP 插件。
- 需要找到 `router.exe` 或类似启动命令。
- 需要写 Codex / Claude / Cursor 的 MCP 配置文件。
- Rhino 安装在非默认路径时可能遇到 `rhino_not_installed` 之类问题。
- 运行失败时很难判断是 Rhino、MCP、router、AI 模型、网络还是 API key 的问题。

### 3.2 目标产品要解决的问题

产品应该把用户体验收敛成四步：

1. 打开 Rhino。
2. 打开 AI 面板。
3. 填入模型连接信息。
4. 直接说任务，并在 Rhino 里看到结果。

用户不应该先学会 MCP，才有资格使用 AI 建模。

## 4. 产品形态判断

讨论过三种形态：独立 EXE、Grasshopper 小电池、Rhino 浮动面板。建议优先采用“Rhino 插件浮动面板 + 本地 agent runtime”，Grasshopper 小电池作为第二入口，独立 EXE 作为后台或安装器，而不是主交互入口。

### 4.1 Rhino 浮动面板

这是最接近目标用户心智的入口。

优点：

- 用户在 Rhino 里工作，AI 也在 Rhino 里出现。
- 对话框可以像截图里那样浮在视口旁边或作为 Rhino panel 停靠。
- 可以显示连接状态、模型状态、当前文件、操作日志、确认按钮。
- 能直接引导用户打开 Rhino、启动 MCP、运行测试。

缺点：

- Rhino 插件开发比单纯网页或 CLI 更复杂。
- Windows 上可以使用 WebView2 做现代 UI，macOS 需要另选实现或降级到 Eto.Forms。
- 长时间 AI 任务不能阻塞 Rhino 主线程。

判断：适合作为主产品形态。

### 4.2 Grasshopper 小电池

适合作为参数化工作流入口，但不适合作为唯一入口。

适合做：

- `AI Prompt`：输入一句设计意图。
- `AI Run`：触发生成或修改定义。
- `AI Result`：输出文本、JSON、几何引用、错误信息。
- `AI Bake / Preview`：把 AI 结果转成 Rhino 几何或预览。
- `AI Param`：让 AI 根据说明生成 slider、panel、component 组合。

不适合做：

- API key 管理。
- 长对话历史。
- 复杂错误诊断。
- 安装引导。
- 用户权限确认。

关键原则：不要把 API key 存在 `.gh` 文件里。应该存在 Windows Credential Manager、macOS Keychain 或产品自己的安全配置区。

判断：适合 V1.5 或 V2，作为 Rhino 面板的补充入口。

### 4.3 独立 EXE

独立 EXE 更适合作为后台 runtime、安装器、更新器，而不是主交互入口。

适合做：

- 本地 agent 服务。
- 模型 API 请求。
- MCP router 管理。
- 日志收集。
- 自动更新。
- 安装 Rhino MCP Platform。
- 检查 Rhino 路径和版本。

不适合单独做主入口的原因：

- 建筑师主要工作界面是 Rhino，不是另一个桌面软件。
- EXE 如果不嵌入 Rhino，会让用户在两个窗口之间来回切换。
- EXE 很难自然表达“当前 Rhino 文件、当前选择物体、当前视口”的上下文。

判断：作为后台能力很重要，但主体验仍应在 Rhino 内。

## 5. 推荐产品结构

```text
Rhino 浮动 AI 面板
    ↓
本地 agent runtime / exe
    ↓
模型服务适配层
OpenAI / Anthropic / DeepSeek / OpenAI-compatible / Local LLM
    ↓
Rhino MCP router
    ↓
Rhino MCP plugin
    ↓
Rhino / Grasshopper
```

### 5.1 为什么不要把所有东西都塞进 Rhino 插件

AI agent 会有较长的推理、重试、工具调用、网络等待和日志记录过程。如果全部放在 Rhino 插件内部，失败时更容易卡住 Rhino。更稳的方式是：

- Rhino 插件只负责 UI、状态显示、用户确认、与 Rhino 交互。
- 本地 runtime 负责 agent loop、模型请求、MCP 调用、日志和错误恢复。
- Rhino MCP router 继续承担 Rhino 控制桥接层。

这样 Rhino 仍然是设计软件，不变成一个容易被 AI 任务拖死的网络客户端。

## 6. 核心用户流程

### 6.1 第一次使用

```text
用户安装插件
↓
打开 Rhino
↓
AI 面板自动出现或从菜单打开
↓
面板检查 Rhino MCP Platform 是否可用
↓
用户填写 API key / base URL / model
↓
点击测试模型连接
↓
点击测试 Rhino 连接
↓
产品创建一个简单测试盒子或读取当前场景
↓
进入正常对话
```

### 6.2 日常使用

```text
打开 Rhino 文件
↓
打开 AI 面板
↓
输入任务
↓
AI 先说明准备做什么
↓
需要改模型时弹出确认
↓
执行
↓
返回结果、日志、可撤回记录
```

### 6.3 示例任务

- “帮我把当前模型按楼层整理图层。”
- “生成一个 30m x 20m x 8m 的展厅草模，入口朝南。”
- “检查这些曲线是否闭合，不能闭合的标红。”
- “做一个可调节层数、扭转角、楼板半径的 Grasshopper 塔楼定义。”
- “把选中的体块按 8m 柱网生成结构线。”
- “给当前方案生成三个体量变体，但不要删除原模型。”

## 7. 产品界面模块

### 7.1 浮动对话区

核心区域类似聊天窗口：

- 用户输入任务。
- AI 回复计划和结果。
- 显示正在调用的工具。
- 对危险操作要求确认。
- 支持停止当前任务。

### 7.2 连接设置区

最少需要：

- Provider：OpenAI、Anthropic、DeepSeek、OpenAI-compatible、本地模型。
- Base URL。
- API key。
- Model。
- Test model。
- Test Rhino。

高级设置可以隐藏：

- 温度。
- 最大输出长度。
- 工具调用超时。
- 是否允许运行脚本。
- 是否允许保存文件。
- 是否允许删除对象。

### 7.3 Rhino 状态区

显示：

- Rhino 版本。
- 当前文件。
- Rhino MCP 连接状态。
- 当前 slot / session。
- 当前选择对象数量。
- Grasshopper 是否打开。

### 7.4 操作确认区

需要确认的操作：

- 删除对象。
- 覆盖保存文件。
- 执行 Python / C# 脚本。
- 批量修改图层、材质、块。
- 访问网络资源。
- 发送截图或模型摘要给模型服务。

### 7.5 日志与回放区

面向小白用户要简化表达：

- “模型连接成功。”
- “Rhino 连接成功。”
- “正在读取当前对象。”
- “已创建 12 个对象。”
- “失败原因：找不到 Rhino MCP 插件。”
- “建议：打开 Rhino 后运行 MCPStart。”

面向高级用户可以展开技术日志：

- MCP tool name。
- 请求参数。
- 返回结果。
- router 路径。
- 端口。
- 错误栈。

## 8. 技术模块

### 8.1 Rhino 插件

职责：

- 提供 Rhino 内浮动 UI 或停靠面板。
- 读取 Rhino 当前文档、选择、视口状态。
- 启动或连接本地 runtime。
- 接收 runtime 的操作请求并映射到 Rhino MCP 或 RhinoCommon。
- 展示确认弹窗和结果。

可选技术：

- Windows 优先：Rhino plugin + WebView2。
- 跨平台优先：Rhino plugin + Eto.Forms。
- 混合方案：Windows 用 WebView2，macOS 先用 Eto.Forms 或浏览器面板。

推荐 MVP：Windows + Rhino 8 + WebView2。原因是目标截图是现代浮窗体验，Windows Rhino 用户也更容易先验证。

### 8.2 本地 agent runtime

职责：

- 管理模型调用。
- 管理工具调用循环。
- 调用 Rhino MCP router。
- 做任务分解、重试、错误解释。
- 记录日志。
- 管理用户权限。
- 统一适配不同模型服务。

可选技术：

- Node.js：适合 MCP SDK、前端生态、打包 UI。
- .NET：适合 Windows 桌面、Rhino 生态、企业安装。
- Python：适合快速原型，但打包和长期分发更麻烦。

推荐 MVP：Node.js 或 .NET 二选一。若优先快速接 MCP 和多模型生态，Node.js 更快；若优先 Windows 安装体验和 Rhino 技术栈一致性，.NET 更稳。

### 8.3 模型服务适配层

用户只需要填写：

- API key。
- Base URL。
- Model。

产品内部需要处理：

- OpenAI-compatible API。
- Anthropic API。
- DeepSeek / Qwen / Moonshot 等国内常见服务。
- 本地模型服务，如 LM Studio / Ollama。
- 模型是否支持 tool calling。
- 模型不支持 tool calling 时的降级策略。

MVP 应优先支持 OpenAI-compatible，因为它能覆盖 OpenAI、DeepSeek、Qwen、Moonshot、OpenRouter、LM Studio 等大量入口。

### 8.4 Rhino 执行层

第一版建议复用 Rhino MCP Platform，而不是重写 Rhino 控制协议。

原因：

- 官方 Rhino MCP 已经提供 router、plugin、工具注册、Grasshopper 工具、截图、对象列表、脚本执行等能力。
- 官方 router 是 Rhino 外部进程，可以启动 Rhino、处理多个 Rhino 实例、降低 Rhino 内部崩溃风险。
- 本地已经验证过：官方 Yak 包 + router 配置 + Rhino 路径修复可以跑通 Codex 到 Rhino 的控制链路。

后续可以考虑直接接 RhinoCommon，但不建议第一版这么做。直接接 RhinoCommon 会把大量工具协议、权限、安全、错误处理、Grasshopper 兼容都变成自己的负担。

### 8.5 安全与权限

产品必须默认保守：

- 默认不允许删除对象，除非用户确认。
- 默认不允许覆盖保存，除非用户确认。
- 默认不允许执行任意脚本，除非用户打开“高级模式”。
- API key 不写入 `.3dm` 或 `.gh` 文件。
- 聊天记录和日志默认只保存在本机。
- 截图、模型摘要、对象名称发送给模型前，应让用户知道。

安全模式建议：

| 模式 | 适合用户 | 行为 |
| --- | --- | --- |
| Safe | 小白用户 | 只允许读取、创建新对象、非破坏性修改 |
| Design | 普通设计 | 允许修改选中对象，但删除和保存需确认 |
| Power | 高级用户 | 允许脚本、批处理、Grasshopper 自动构建 |

## 9. 竞品与参照产品分析

这里的“竞品”不一定是直接商业竞争，而是技术模式参照。

### 9.1 Cline

参考链接：[Cline MCP 文档](https://docs.cline.bot/mcp/mcp-overview)

模式：

- IDE 插件 UI。
- 用户配置 MCP server。
- 支持本地 STDIO server 和远程 HTTP/SSE server。
- 支持配置凭证和环境变量。
- 支持测试工具是否出现。
- 强调 MCP server 信任、密钥保存、工具调用审核。

对本产品的启发：

- “插件 UI + 用户自己的模型服务 + MCP 工具”是成立的。
- 需要让用户看到工具连接状态。
- 需要把配置过程 UI 化，而不是让用户直接写 JSON/TOML。
- 需要明确安全边界，尤其是 auto approve。

与本产品区别：

- Cline 面向开发者和 IDE。
- 本产品面向建筑师和 Rhino。
- Cline 用户能接受配置文件，建筑师用户不应该被迫接受。

### 9.2 BlenderMCP

参考链接：[BlenderMCP GitHub](https://github.com/ahujasid/blender-mcp)

模式：

- Blender addon 在 Blender 内启动 socket server。
- MCP server 连接 Blender addon。
- AI 可以创建、修改、删除 Blender 对象，控制材质，读取场景，执行 Python。

对本产品的启发：

- “3D 软件插件 + 本地桥接服务 + AI 操作场景”已经被验证。
- 3D 创作软件需要场景读取、截图、对象操作、脚本执行。
- 插件端和 MCP server 分离是合理的。

与本产品区别：

- BlenderMCP 更偏开源工具和创意 3D。
- Rhino 用户更关注精确尺寸、图层、曲线、NURBS、Grasshopper、建筑工作流。
- 建筑师对“删除、覆盖、批量修改”的安全感要求更高。

### 9.3 MCP Unity

参考链接：[MCP Unity GitHub](https://github.com/CoderGamester/mcp-unity)

模式：

- Unity Editor 内有 Server Window。
- Unity 内启动 WebSocket server。
- 外部 Node.js MCP server 作为桥接。
- 支持 Cursor、Claude Code、Codex、Windsurf、Copilot 等客户端。
- 用户可在 Unity UI 中配置、启动服务、复制 MCP 配置。

对本产品的启发：

- “专业软件内部服务窗口 + 外部 MCP bridge + 多 AI 客户端”非常接近本产品。
- Server Window 这个设计值得借鉴：用户可以看到连接状态、端口、客户端连接。
- 但本产品应该再往前走一步：不只是帮用户复制 MCP 配置，而是直接在 Rhino 里完成聊天和模型设置。

与本产品区别：

- MCP Unity 仍偏开发者和游戏引擎用户。
- 本产品要更像建筑师工具，而不是开发工具。
- 本产品不应要求用户打开另一个 AI IDE 才能工作。

### 9.4 Figma Context MCP / Framelink

参考链接：[Figma Context MCP GitHub](https://github.com/GLips/Figma-Context-MCP)

模式：

- 为 AI coding agent 提供 Figma layout 信息。
- 更偏上下文读取和前端还原，不是直接控制几何建模。

对本产品的启发：

- 设计软件上下文可以变成 AI 可调用资源。
- AI 不一定只“生成”，也可以先“理解当前设计状态”。

与本产品区别：

- Figma MCP 主要服务 UI / 前端代码生成。
- Rhino 产品需要处理真实几何、单位、图层、Grasshopper、视口和可逆操作。

### 9.5 Rhino MCP Platform

参考链接：[Rhino MCP GitHub](https://github.com/mcneel/RhinoMCP)

模式：

- Rhino MCP Server for AI Agents。
- 官方文档支持 Claude Desktop、Claude Code、GitHub Copilot、OpenAI Codex、Gemini CLI、本地模型等。
- 提供 Rhino / Grasshopper 操作能力。
- 有外部 router，可以在 Rhino 外处理 MCP 请求。

对本产品的启发：

- 执行层已经存在，不应该第一时间重造。
- 产品机会不在“再写一个 Rhino MCP”，而在“把 Rhino MCP 包成普通建筑师能用的 AI 产品”。

与本产品区别：

- Rhino MCP Platform 是底层平台和开发者工具。
- 本产品是用户端工作台。
- Rhino MCP 解决“AI 怎么控制 Rhino”，本产品解决“建筑师怎么舒服、安全、稳定地使用 AI 控制 Rhino”。

### 9.6 竞品结论

目前看到的是：

- IDE 领域已有成熟形态：Cline / Cursor / Claude Code。
- 3D 和设计软件已有验证形态：BlenderMCP / MCP Unity / Figma MCP。
- Rhino 已有官方 MCP 执行层。
- 但缺少一个真正面向建筑师的 Rhino 内 AI 产品壳。

所以机会点不是“发明 MCP 控制 Rhino”，而是：

- 安装更简单。
- UI 更像设计软件。
- 权限更安全。
- 任务更懂建筑语境。
- Grasshopper 工作流更自然。
- 报错对小白更友好。

## 10. MVP 范围建议

### 10.1 MVP 应该做

- Windows Rhino 8 插件。
- Rhino 内浮动聊天面板。
- 模型设置：OpenAI-compatible `base URL`、`API key`、`model`。
- Test model。
- Test Rhino。
- 自动发现或安装 Rhino MCP Platform。
- 调用 Rhino MCP router。
- 支持读取当前对象、创建简单几何、运行安全脚本、获取视口截图。
- 支持 Grasshopper 启动和简单定义生成。
- 操作日志。
- 删除、保存、脚本执行前确认。

### 10.2 MVP 不应该做

- 不要一开始支持所有 CAD / BIM 软件。
- 不要一开始自研完整 Rhino 执行协议。
- 不要一开始做团队云协作。
- 不要一开始做完整建筑规范审查。
- 不要一开始承诺自动完成完整建筑设计。
- 不要把 Grasshopper 小电池作为唯一入口。

### 10.3 第一版成功标准

用户可以在不碰命令行的情况下完成：

1. 打开 Rhino。
2. 打开 AI 面板。
3. 填 key、link、model。
4. 点击测试连接。
5. 输入“创建一个 10m x 6m x 3m 的盒子，并命名为 TestBox”。
6. Rhino 中出现对象。
7. 输入“把它放到 AI_Test 图层，材质改成半透明蓝色”。
8. Rhino 中结果正确。
9. 输入“打开 Grasshopper，做一个可调层数的塔楼定义”。
10. Grasshopper 中出现可调定义。

## 11. 技术风险

### 11.1 模型能力不稳定

不是所有模型都擅长工具调用。即使 API 兼容，也可能出现：

- 不按 schema 调工具。
- 忘记单位。
- 生成错误脚本。
- 反复重试浪费 token。

应对：

- 优先支持强 tool calling 模型。
- 加入系统提示和工具调用约束。
- 对 Rhino 操作做结构化中间层。
- 失败后让 AI 读取错误并修复，而不是直接把错误抛给用户。

### 11.2 Rhino 主线程与长任务

Rhino 插件不能被长时间 AI 任务阻塞。

应对：

- agent loop 放到外部 runtime。
- Rhino 插件只处理 UI 和必要调用。
- 所有耗时任务显示进度和停止按钮。

### 11.3 安装与路径问题

Windows 上 Rhino 可能不在 `C:\Program Files\Rhino 8`，Yak、router、插件目录也可能变化。

应对：

- 优先读注册表和 Rhino 自身路径。
- 找不到时引导用户选择 Rhino 安装目录。
- 能自动修复的自动修复。
- 不轻易要求用户安装 .NET SDK 或从源码构建。

### 11.4 API key 安全

用户会把真实 key 填进产品。

应对：

- 不在纯文本项目文件里保存 key。
- Windows 用 Credential Manager。
- macOS 用 Keychain。
- 日志里永远打码。
- 导出诊断包前自动去敏。

### 11.5 专业责任边界

AI 可能生成错误建筑方案、错误尺寸、错误结构逻辑。

应对：

- 产品文案明确“设计辅助，不替代专业审查”。
- 对尺寸、单位、对象数量给出可核查报告。
- 重要修改前让用户确认。
- 提供“检查当前模型”而不是只提供“自动生成”。

## 12. 推荐路线

### 12.1 第一阶段：包装现有 Rhino MCP

目标：让小白用户不用配置 Codex / Claude / Cursor，也能在 Rhino 里调用 AI。

技术选择：

- Rhino 8 Windows 插件。
- WebView2 浮动面板。
- 本地 runtime。
- OpenAI-compatible API。
- Rhino MCP Platform 作为执行层。

### 12.2 第二阶段：加入 Grasshopper 小电池

目标：让参数化用户可以把 AI 放进 GH 流程。

能力：

- AI Prompt。
- AI Generate Definition。
- AI Explain Definition。
- AI Repair Script。
- AI Bake。

### 12.3 第三阶段：建筑专业工作流

目标：从“能控制 Rhino”升级成“懂建筑设计任务”。

能力：

- 场地体量生成。
- 展厅 / 办公 / 体育建筑草模模板。
- 规范检查提示。
- 视线分析 / 柱网 / 层高 / 疏散初步检查。
- 图层和命名规范。
- 方案变体管理。

## 13. 关键产品原则

1. 用户不需要知道 MCP 是什么。
2. 用户不需要打开终端。
3. 用户不需要复制 router 路径。
4. 用户只需要知道自己的模型服务信息。
5. 所有危险操作都要看得见、能确认、能停止。
6. 第一版要少做，但要真的跑通 Rhino。
7. 优先复用 Rhino MCP Platform，不急着改源码。
8. Grasshopper 小电池是补充入口，不是主入口。
9. 产品价值在“建筑师可用”，不是“技术上能连”。

## 14. 当前判断

技术上可行，市场上有参照，Rhino/AEC 垂直方向有空位。

最稳的产品定位是：

> Rhino 里的 AI 设计助手，把 Rhino MCP 包装成建筑师能直接使用的浮动对话工具。

最稳的第一版不是“万能建筑智能体”，而是：

> 一个能稳定连接模型、稳定连接 Rhino、能创建和修改几何、能生成简单 Grasshopper 定义、能解释错误的小型本地 AI 工作台。

## 15. 资料来源

- [Cline MCP 文档](https://docs.cline.bot/mcp/mcp-overview)
- [BlenderMCP GitHub](https://github.com/ahujasid/blender-mcp)
- [MCP Unity GitHub](https://github.com/CoderGamester/mcp-unity)
- [Figma Context MCP GitHub](https://github.com/GLips/Figma-Context-MCP)
- [Rhino MCP Platform GitHub](https://github.com/mcneel/RhinoMCP)
- 本地 Rhino MCP 安装与排错经验：Yak 官方包、router 配置、非默认 Rhino 路径、`spawn_slot` / `list_slots` / `list_objects` 验证链路。
