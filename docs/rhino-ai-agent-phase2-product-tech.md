# Rhino AI Agent Phase 2 Product Tech Plan

Status: execution document for turning the internal demo into a product-like Rhino MCP agent.

## 1. Goal

Phase 2 upgrades Rhino AI Agent from a JSON-plan executor into an MCP-native tool-calling agent that is closer to the Codex shell experience:

- Discover live Rhino MCP tools and schemas at runtime.
- Let the model call tools, observe results, and continue.
- Keep common Rhino edits stable through local templates.
- Show useful diagnostics in the Rhino panel.
- Ship a copy-install release folder that does not depend on source paths.

Phase 2 stays on Windows + Rhino 8 + .NET and continues to reuse the official Rhino-MCP-Platform Yak package and router.

## 2. Current Gap

The internal demo proved the basic chain:

`Rhino panel -> local runtime -> model API -> Rhino MCP router -> Rhino document`

The missing product capabilities are:

- No dynamic MCP tool discovery in the old flow.
- No model-facing MCP `inputSchema` usage.
- No observe-and-retry agent loop.
- Tool names were partly hard-coded and could include tools not exposed by the current MCP server.
- Safety scanning could misread JSON-escaped script text.
- The UI did not show real tools, slot state, or recent tool calls.
- The plugin still favored development output paths.
- There was no copy-install release layout.

## 3. Agent Architecture

The runtime owns the agent loop.

1. Locate the official Rhino MCP router from the Yak package directory.
2. Start one MCP client per user execution request.
3. Call `ListToolsAsync()` and cache the live tool descriptors.
4. Convert MCP tool descriptors into OpenAI-compatible `tools` definitions.
5. Send user task plus tool definitions to the configured model.
6. Execute returned tool calls through the same MCP client.
7. Feed each tool result back to the model.
8. Stop when the model returns a final message or after 6 tool steps.
9. Fall back to the older JSON plan path only when tool calling is unavailable.

The runtime must not promise tools that are not present in the live MCP tool list.

## 4. Rhino Operation Stability Layer

Common low-ambiguity tasks should not rely on free-form model scripts. The runtime should recognize and template:

- List document objects.
- Scale selected objects.
- Move selected or named objects.
- Rotate selected or named objects.
- Rename objects.
- Change object layer.
- Select by name.

Templates use `run_python` with `__rhino_doc__`, then verify with `list_objects` when available.

Geometry creation, including boxes and arrays, should go through the MCP tool-calling agent so the model can reason over count, layout, naming, spacing, and verification instead of being intercepted by a narrow local template.

## 5. Safety Permissions

Phase 2 keeps three product modes:

| Mode | User | Allowed by default |
| --- | --- | --- |
| Safe | first-time users | read scene, create new objects, simple non-destructive edits |
| Design | normal design work | modify selected objects, create layers, run safe Rhino scripts |
| Power | advanced users | broader scripts and batch operations after explicit user opt-in |

Always blocked in Phase 2:

- File open/save/close MCP tools.
- Local file paths such as `C:\...` or UNC paths.
- URLs and network client usage inside scripts.
- Environment-variable access.
- External process or shell execution.

The safety scanner must inspect raw argument strings, not JSON-serialized arguments, to avoid false positives on Python syntax.

## 6. UI Diagnostics

The Rhino panel should expose enough state to debug without a terminal:

- runtime status and execution mode
- router path
- current slot state
- number and names of live MCP tools
- recent tool calls with status and result summary
- clear distinction between model errors, MCP disconnects, Rhino document errors, safety blocks, and script errors

Small-user text stays simple. Detailed tool names and summaries live in an expandable diagnostics area.

## 7. Packaging

Phase 2 introduces a copy-install release folder:

`release/RhinoAiAgent/`

Required contents:

- `RhinoAiAgent.rhp`
- `RhinoAiAgent.deps.json`
- WebView2 DLL dependencies
- `wwwroot/`
- `runtime/RhinoAiAgent.Runtime.exe`
- runtime dependencies
- `README_INSTALL.txt`

The plugin must look for runtime in its own folder first:

`<plugin-folder>/runtime/RhinoAiAgent.Runtime.exe`

Development paths are fallback only. Logs should be written under:

`%LOCALAPPDATA%\RhinoAiAgent\logs`

Yak packaging is the next packaging step after the copy-install folder is stable. A Windows installer comes after Yak.

## 8. Development Steps

### Phase 2A: MCP Tool Agent

- Add `/tools`.
- Add live `ListToolsAsync()` discovery.
- Add enhanced `/health` fields.
- Add OpenAI-compatible tool-calling loop.
- Keep JSON plan fallback.

Acceptance:

- `/tools` returns real MCP tool names and schemas.
- `/execute` can call `list_objects` through the model tool loop.

### Phase 2B: Rhino Templates and Safety

- Add list/scale-selection templates.
- Add more object edit templates incrementally.
- Fix safety scanner to inspect raw strings only.
- Block file/network/env/process access.

Acceptance:

- Creation tasks such as `Create a 10m x 6m x 3m box named TestBox` go through the MCP tool-calling agent.
- `Scale selected objects by 2x` succeeds without a false path block.
- A path or URL request is blocked with a specific reason.

### Phase 2C: Diagnostics UI

- Show tools, router, slot, recent tool calls.
- Render tool-call results in the chat.
- Keep Stop connected to `/cancel`.

Acceptance:

- User can tell whether Rhino MCP is connected and which tools are available.
- Recent tool calls are visible without opening logs.

### Phase 2D: Copy Install

- Add release package script.
- Build plugin and runtime into `release/RhinoAiAgent/`.
- Make runtime lookup source-path independent.
- Write logs to AppData.

Acceptance:

- Copying `release/RhinoAiAgent/` to another folder still allows the plugin to start its runtime.
- The release folder contains no source-only paths such as `.runtime/mcp-open-fixed`.

## 9. Test Scenarios

- `List the objects in the current Rhino document.`
- `Create a 10m x 6m x 3m box named TestBox.`
- `把选中的物体放大 2 倍`
- Ask for a nonexistent tool and verify the UI says it is not exposed by current MCP.
- Ask to read `C:\Users\...` and verify safety block.
- Ask to access `https://example.com` and verify safety block.
- Run from `release/RhinoAiAgent/` and verify runtime starts from `runtime/`.

## 10. Defaults

- Prefer MCP tools over direct RhinoCommon in the plugin.
- Prefer templates for common edits.
- Prefer one MCP client per user execution.
- Prefer existing Rhino slots; spawn at most one slot when none exists.
- Do not modify official Rhino MCP source during Phase 2.
