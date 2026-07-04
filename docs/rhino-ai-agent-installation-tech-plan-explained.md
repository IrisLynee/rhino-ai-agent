# Rhino AI Agent 安装技术方案解释版

本文是在“安装与分发计划”的基础上整理出的技术解释版。它保留原计划条目，并在每个条目后补充说明，方便非技术背景的人理解整体方案。

## 0. 核心目标

**原版条目：把当前 copy-install 演示包升级成内测一键安装包。**

说明：现在的安装方式还偏开发者，需要复制文件夹、手动加载 `.rhp`、手动确认官方 MCP 包。下一步目标是把这些动作交给安装器，让普通用户只需要“下载安装包 -> 双击 -> 重启 Rhino -> 打开菜单”。

**原版条目：默认采用“内测一键安装器 + 自动安装官方 Rhino-MCP-Platform 依赖”。**

说明：这个产品不直接重写 Rhino MCP，而是复用 McNeel 官方 MCP 底座。安装器负责检查并安装这个底座，用户不需要知道 MCP、router、Yak 是什么。

## 1. 三元安装流程

```mermaid
flowchart LR
    subgraph A["用户"]
        A1["下载安装包"]
        A2["双击安装"]
        A3["打开或重启 Rhino"]
        A4["从 Rhino 菜单打开 AI 助手"]
        A5["填写 API Key，开始使用"]
    end

    subgraph B["安装器"]
        B1["检查 Rhino 8"]
        B2["找到 Yak 安装工具"]
        B3["检查官方 Rhino-MCP-Platform"]
        B4["自动安装官方 MCP 依赖"]
        B5["安装 Rhino AI Agent 插件包"]
        B6["写安装日志和结果提示"]
    end

    subgraph C["Rhino 与后台"]
        C1["Rhino 8"]
        C2["官方 Rhino MCP router"]
        C3["Rhino AI Agent 插件"]
        C4["本地 AI runtime"]
        C5["DeepSeek / 其他模型服务"]
    end

    A1 --> A2 --> B1 --> B2 --> B3
    B3 --> B4 --> B5 --> B6
    B4 --> C2
    B5 --> C3
    A3 --> C1
    A4 --> C3
    C3 --> C4
    C4 --> C2
    C4 --> C5
    A5 --> C3
```

说明：这个图分成三方。用户只做很少动作；安装器做环境检查和安装；Rhino 与后台负责真正运行 AI 助手。

理想用户流程是：

```text
下载 RhinoAiAgentSetup.exe
-> 双击安装
-> 安装器自动检查 Rhino 和官方 MCP
-> 自动安装 Rhino AI Agent
-> 用户重启 Rhino
-> Rhino 菜单里出现 AI 助手
-> 用户点开，填写 API Key，开始使用
```

## 2. 关键技术部件

**原版条目：`.yak` 包。**

说明：`.yak` 是 Rhino 官方插件包格式，类似“Rhino 插件安装包”。我们把 `.rhp` 插件、网页 UI、后台 runtime 一起放进去，让 Rhino 能按正规方式安装。

**原版条目：`.rhp` 插件。**

说明：`.rhp` 是 Rhino 插件本体。它负责在 Rhino 里提供菜单、命令和 AI 面板入口。

**原版条目：本地 AI runtime。**

说明：这是一个后台小程序。它不直接显示界面，而是负责接收面板请求、调用 AI 模型、调用 Rhino MCP router、整理执行结果。

**原版条目：官方 Rhino-MCP-Platform。**

说明：这是 McNeel 官方提供的 Rhino MCP 能力，里面包含 router。router 是“AI 和 Rhino 之间的桥”，负责把工具调用真正送进 Rhino。

**原版条目：Windows Credential Manager。**

说明：这是 Windows 自带的安全凭据保存位置。API key 不应该写进项目文件，也不应该明文放在普通配置文件里，后续应存在这里。

## 3. Key Changes

**原版条目：打包从 `release/RhinoAiAgent/` copy-install 升级为 `RhinoAiAgent-<version>-rh8-win.yak`。**

说明：copy-install 只是“把文件夹拷过去”，容易漏文件，也不会自然出现在 Rhino 包管理流程里。Yak 包更接近正式插件安装方式。

**原版条目：包内包含 `RhinoAiAgent.rhp`、`wwwroot/`、WebView2 兼容依赖、`runtime/`、`README_INSTALL.txt`、`manifest.yml`。**

说明：这些分别对应 Rhino 插件、面板网页、浏览器控件依赖、后台程序、安装说明和 Yak 包描述文件。缺任何一块都可能导致安装后打不开或运行不完整。

**原版条目：runtime 改为 `win-x64` self-contained 发布。**

说明：这样用户电脑不需要单独安装 .NET Runtime，更接近真正的一键安装。代价是安装包会变大，但对小白用户更友好。

**原版条目：新增 Windows bootstrapper 安装器。**

说明：bootstrapper 就是最外层的 `RhinoAiAgentSetup.exe`。它负责自动检查 Rhino、调用 Yak、安装官方 MCP 依赖、安装你的 Yak 包。

**原版条目：插件增加 Rhino 菜单入口。**

说明：现在用户要输入 `AIAssistantPanel` 命令。后续应该在 Rhino 菜单里直接看到入口，降低使用门槛。

**原版条目：API key 从临时输入升级为 Windows Credential Manager 存储。**

说明：用户第一次填 key 后，下次不用重复填写，同时避免把密钥暴露在普通文件里。

## 4. Iteration Plan

**原版条目：Iteration 1，先收口 Phase 2 稳定性。**

说明：先确保产品功能本身稳定，再做安装器。否则安装流程做得再顺，用户装好后功能不稳定，仍然会失败。

**原版条目：完成对象创建、阵列、命名、图层、验证模板。**

说明：AI 自由写 Rhino 脚本不够稳定，所以常见操作要做成更可靠的内部模板，比如创建多个盒子、放大选中对象、改图层。

**原版条目：隐藏或阻止文件、网络、环境变量、外部进程类高风险 MCP 工具。**

说明：这是安全边界。AI 可以建模，但不应该随便读本机文件、访问网址、启动程序或改系统环境。

**原版条目：Iteration 2，产出本地 Yak 包。**

说明：这是从“拷贝文件夹”进入“Rhino 正规插件包”的第一步。先能在本机安装本地 `.yak`，再考虑公开发布。

**原版条目：Iteration 3，产出内测一键安装器。**

说明：安装器把 Yak 包安装、官方 MCP 依赖安装、环境检查都包起来，目标是给真实用户测试。

**原版条目：Iteration 4，内测发布与回归。**

说明：用多台真实机器测试，包括 Rhino 装在 C 盘、D 盘、没装官方 MCP、有旧版本、有无网络等情况。

## 5. Public Interfaces

**原版条目：保留 Rhino 命令 `AIAssistantPanel`。**

说明：命令入口适合调试和高级用户，也能作为菜单背后的实际调用命令。

**原版条目：新增 Rhino 菜单入口。**

说明：菜单入口面向普通用户。用户不需要记命令，只需要点击菜单。

**原版条目：发布产物包括 `.yak` 和 `.exe`。**

说明：`.yak` 是 Rhino 插件包，适合开发者和未来 Rhino 包服务器；`.exe` 是普通用户的一键安装器。

**原版条目：`GET /health` 保持兼容。**

说明：这是后台 runtime 的健康检查接口。插件面板通过它判断后台是否运行、MCP 是否连上、工具数量是否正常。

**原版条目：新增 credential 操作逻辑。**

说明：用于保存、读取、清除 API key 状态。真实 key 只存 Windows Credential Manager，不进项目文件。

## 6. Test Plan

**原版条目：测试 Rhino 8 在 C 盘和 D 盘。**

说明：官方 router 曾经对非默认路径敏感，所以必须测试 Rhino 不在 `C:\Program Files\Rhino 8` 的情况。

**原版条目：测试官方 Rhino-MCP-Platform 未安装和已安装两种情况。**

说明：未安装时安装器要能自动装；已安装时不能重复破坏已有环境。

**原版条目：测试无网络失败提示。**

说明：如果安装官方 MCP 依赖需要联网，无网络时不能静默失败，要告诉用户原因和下一步。

**原版条目：测试 Rhino 菜单能打开面板并启动 runtime。**

说明：这是用户真实体验的核心链路：打开 Rhino，点菜单，看到面板，后台自动准备好。

**原版条目：测试建模任务和安全拦截。**

说明：既要确认 AI 能创建对象、阵列、缩放，也要确认它不能越界读文件、访问网址或执行危险操作。

## 7. Assumptions

**原版条目：本轮只做 Windows + Rhino 8。**

说明：先把一个主流环境打透，不同时做 macOS、Rhino 7、Grasshopper 独立入口，避免复杂度失控。

**原版条目：不修改 McNeel 官方 Rhino-MCP-Platform 源码。**

说明：官方底座已经能用，改源码会带来维护和兼容成本。产品价值是把它包装成普通设计师能用的 AI 工具。

**原版条目：不把官方 Rhino-MCP-Platform 打进我们的包。**

说明：这可以避免授权、版本冲突和更新问题。正确做法是安装器检测后通过官方 Yak 安装。

**原版条目：公开发布放到内测稳定之后。**

说明：先用本地 `.yak` 和一键安装器验证真实机器问题，再考虑 Rhino 包服务器或更正式的公开渠道。
