# Rhino AI Agent

这是我做的一个 Rhino AI 助手。
我想把 AI 接进 Rhino 里，让它不只是聊天，而是真的能帮我看模型、建东西、改物体、整理图层，出错了也能尽量自己修正。
这个项目的目标是把 Codex 直接连接 Rhino MCP 那种体验，做成一个更容易安装、也更适合日常使用的 Rhino 插件。
English
This is a Rhino AI assistant I’m building.
I want to connect AI directly into Rhino, so it can do more than chat: it can inspect the model, create geometry, edit objects, organize layers, and try to fix mistakes when something goes wrong.
The goal is to bring the Codex + Rhino MCP experience into a Rhino plugin that is easier to install and use in everyday work.

## Current Scope

- Runtime: .NET 8 local HTTP service.
- Plugin: Rhino 8 command plus minimal Windows Forms + WebView2 panel.
- Model target: DeepSeek first, OpenAI-compatible shape.
- Rhino execution: reuse Rhino MCP Platform.

## Local Runtime

```powershell
dotnet run --project .\src\RhinoAiAgent.Runtime\RhinoAiAgent.Runtime.csproj
```

Default URL:

```text
http://127.0.0.1:37892
```

Health check:

```text
GET /health
```

Current runtime endpoints:

```text
GET  /health
POST /settings/model
POST /test/model
POST /test/rhino
POST /chat
POST /plan
```

`/test/model`, `/chat`, and `/plan` accept a DeepSeek/OpenAI-compatible model config in the request body. Do not store real API keys in this repository.

Verified so far:

- `GET /health` returns `status: ok`.
- `POST /test/model` returns a clear missing-key message when no API key is provided.
- `POST /chat` returns a clear missing-key message when no API key is provided.
- `POST /plan` returns a clear missing-key message when no API key is provided.
- `POST /test/rhino` uses the official `ModelContextProtocol.Core` C# client and can call the official Rhino MCP router.
- Full solution builds successfully with .NET 8 SDK.

Router state note:

- The official router writes runtime state to `%LOCALAPPDATA%\McNeel\rhino-mcp\state.db` by default.
- In sandboxed development environments, that folder can be read-only and `rhino-mcp-router.exe` may crash with Windows error `0xe0434352`.
- The runtime now detects this and uses a temporary `RHINO_MCP_HOME` only when the default router state folder is not writable.

## Rhino Plugin

Build:

```powershell
dotnet build .\src\RhinoAiAgent.Plugin\RhinoAiAgent.Plugin.csproj
```

Output:

```text
src\RhinoAiAgent.Plugin\bin\Debug\net8.0-windows\RhinoAiAgent.rhp
```

Command:

```text
AIAssistantPanel
```

The command starts or connects to the local runtime and opens the WebView2 panel.

Known issue: loading the `.rhp` through Rhino MCP with `_PluginManager _Load` is interactive and may block automation. For now, load the plugin manually in Rhino or package it later with Yak.

Manual test path:

```text
E:\data\BIGDATA\code\rhino_mcp\rhino-ai-agent\src\RhinoAiAgent.Plugin\bin\Debug\net8.0-windows\RhinoAiAgent.rhp
```

Manual Rhino test:

1. Open Rhino 8.
2. Load the `.rhp` manually from Rhino's plugin manager, or drag the `.rhp` into Rhino if supported.
3. Run `AIAssistantPanel`.
4. Confirm the floating panel opens.
5. Click `Test Model` after entering a DeepSeek API key.

Do not paste real API keys into documents or screenshots.

API key entry:

- In the prototype panel, enter the DeepSeek key in the `API Key` field.
- The key is sent to the local runtime for that request. It is not written to this repository.
