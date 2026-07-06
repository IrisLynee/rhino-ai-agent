using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

const string DefaultProvider = "deepseek";
const string DefaultModelBaseUrl = "https://api.deepseek.com";
const string DefaultModel = "deepseek-v4-pro";
const string GeminiOpenAiBaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai";
const string GeminiDefaultModel = "gemini-2.5-flash";
const string CredentialTargetName = "RhinoAiAgent.ModelApiKey";
const string ExecutionMode = "mcp-tool-agent";
const string RuntimeBuildMarker = "phase2-no-create-box-template-v2";
const int MaxAgentSteps = 6;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:37892");
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy => policy
        .AllowAnyOrigin()
        .AllowAnyHeader()
        .AllowAnyMethod());
});
builder.Services.AddHttpClient();

var app = builder.Build();
app.UseCors();

var modelSettings = LoadInitialModelSettings();

var executionStateLock = new object();
CancellationTokenSource? activeExecutionCts = null;
DateTimeOffset? activeExecutionStartedAt = null;

var diagnosticsLock = new object();
var lastTools = new List<McpToolDescriptor>();
var lastRouterPath = "";
var lastSlotStatus = "unknown";
var recentToolCalls = new List<ToolCallLog>();

app.MapGet("/health", () =>
{
    var routerPath = FindRhinoMcpRouter() ?? "";
    lock (diagnosticsLock)
    {
        if (!string.IsNullOrWhiteSpace(routerPath))
        {
            lastRouterPath = routerPath;
        }

        return Results.Json(new HealthResponse(
            Status: "ok",
            Service: "RhinoAiAgent.Runtime",
            Version: typeof(Program).Assembly.GetName().Version?.ToString() ?? "dev",
            BuildMarker: RuntimeBuildMarker,
            CanExecute: true,
            ExecutionMode: ExecutionMode,
            SupportsCancel: true,
            IsExecuting: activeExecutionCts is not null,
            RouterPath: lastRouterPath,
            SlotStatus: lastSlotStatus,
            ToolCount: lastTools.Count,
            AvailableTools: lastTools.Select(tool => tool.Name).ToArray(),
            RecentToolCalls: recentToolCalls.TakeLast(12).ToArray(),
            TimeUtc: DateTimeOffset.UtcNow));
    }
});

app.MapGet("/tools", async () =>
{
    var routerPath = FindRhinoMcpRouter();
    if (routerPath is null)
    {
        return Results.Json(new ToolsResponse(false, "Rhino MCP router was not found.", "", []));
    }

    try
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var routerEnvironment = CreateRouterEnvironment();
        await using var client = await CreateRhinoMcpClientAsync(routerPath, routerEnvironment, cts.Token);
        var tools = await DiscoverRhinoToolsAsync(client, cts.Token);
        UpdateToolDiagnostics(routerPath, tools);
        return Results.Json(new ToolsResponse(true, $"Discovered {tools.Count} Rhino MCP tools.", routerPath, tools));
    }
    catch (Exception ex)
    {
        return Results.Json(new ToolsResponse(false, $"Tool discovery failed: {ex.Message}", routerPath, []));
    }
});

app.MapGet("/settings/model", () =>
{
    var hasSavedApiKey = HasSavedApiKey();
    return Results.Json(CreateModelSettingsResponse(modelSettings, hasSavedApiKey));
});

app.MapPost("/settings/model", (ModelSettingsRequest request) =>
{
    modelSettings = MergeSettings(modelSettings, request);

    if (request.ClearSavedApiKey == true)
    {
        DeleteSavedApiKey();
        modelSettings = modelSettings with
        {
            ApiKey = string.IsNullOrWhiteSpace(request.ApiKey) ? "" : NormalizeApiKey(request.ApiKey),
            RememberApiKey = false
        };
    }
    else if (modelSettings.RememberApiKey)
    {
        if (!string.IsNullOrWhiteSpace(modelSettings.ApiKey))
        {
            WriteSavedApiKey(modelSettings.ApiKey);
        }
    }
    else
    {
        DeleteSavedApiKey();
    }

    SaveModelSettings(modelSettings);

    return Results.Json(CreateModelSettingsResponse(modelSettings, HasSavedApiKey()));
});

app.MapPost("/test/model", async (ModelSettingsRequest request, IHttpClientFactory httpClientFactory) =>
{
    var settings = MergeSettings(modelSettings, request);

    if (string.IsNullOrWhiteSpace(settings.ApiKey))
    {
        return Results.Json(new TestResponse(false, "Please enter an API key first."));
    }

    var result = await TestModelAsync(httpClientFactory.CreateClient(), settings, CancellationToken.None);
    return Results.Json(result);
});

app.MapPost("/test/rhino", async () =>
{
    var routerPath = FindRhinoMcpRouter();
    if (routerPath is null)
    {
        return Results.Json(new TestResponse(false, "Rhino MCP router was not found. Install Rhino-MCP-Platform with Yak first."));
    }

    try
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var routerEnvironment = CreateRouterEnvironment();
        await using var client = await CreateRhinoMcpClientAsync(routerPath, routerEnvironment, cts.Token);
        var tools = await DiscoverRhinoToolsAsync(client, cts.Token);
        UpdateToolDiagnostics(routerPath, tools);
        var slot = await EnsureRhinoSlotAsync(client, tools, cts.Token);
        if (string.IsNullOrWhiteSpace(slot))
        {
            return Results.Json(new TestResponse(
                false,
                "Rhino MCP router is available, but no active Rhino MCP slot is connected. Keep the current Rhino open and run MCPStart in that Rhino command line, then click Test Rhino again.\n\nTools: " +
                string.Join(", ", tools.Select(tool => tool.Name))));
        }

        var readiness = await EnsureRhinoReadyAsync(client, tools, slot, cts.Token);
        return Results.Json(new TestResponse(readiness.Ok, $"{readiness.Message}\n\nTools: {string.Join(", ", tools.Select(tool => tool.Name))}"));
    }
    catch (Exception ex)
    {
        return Results.Json(new TestResponse(false, $"Rhino MCP test failed: {ex.Message}"));
    }
});

app.MapPost("/cancel", () =>
{
    lock (executionStateLock)
    {
        if (activeExecutionCts is null)
        {
            return Results.Json(new TestResponse(false, "No Rhino task is currently running."));
        }

        activeExecutionCts.Cancel();
        return Results.Json(new TestResponse(true, "Stop requested for the current Rhino task."));
    }
});

app.MapPost("/chat", async (ChatRequest request, IHttpClientFactory httpClientFactory) =>
{
    if (string.IsNullOrWhiteSpace(request.Message))
    {
        return Results.Json(new ChatResponse("Please enter a message.", false));
    }

    var settings = MergeChatSettings(modelSettings, request);

    if (string.IsNullOrWhiteSpace(settings.ApiKey))
    {
        return Results.Json(new ChatResponse("Please enter an API key first.", false));
    }

    var result = await SendChatAsync(httpClientFactory.CreateClient(), settings, request.Message, maxTokens: 512, CancellationToken.None);
    return Results.Json(new ChatResponse(result.Message, false));
});

app.MapPost("/execute", async (ChatRequest request, IHttpClientFactory httpClientFactory) =>
{
    if (string.IsNullOrWhiteSpace(request.Message))
    {
        return Results.Json(CreateExecuteResponse(false, "Please enter a Rhino task.", false));
    }

    CancellationTokenSource executionCts;
    lock (executionStateLock)
    {
        if (activeExecutionCts is not null)
        {
            var started = activeExecutionStartedAt is null ? "" : $" Started at {activeExecutionStartedAt:HH:mm:ss}.";
            return Results.Json(CreateExecuteResponse(false, $"A Rhino task is already running.{started} Click Stop to cancel it.", false));
        }

        executionCts = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        activeExecutionCts = executionCts;
        activeExecutionStartedAt = DateTimeOffset.Now;
    }

    try
    {
        var cancellationToken = executionCts.Token;
        var routerPath = FindRhinoMcpRouter();
        if (routerPath is null)
        {
            return Results.Json(CreateExecuteResponse(false, "Rhino MCP router was not found. Install Rhino-MCP-Platform with Yak first.", false));
        }

        var settings = MergeChatSettings(modelSettings, request);
        var routerEnvironment = CreateRouterEnvironment();
        await using var client = await CreateRhinoMcpClientAsync(routerPath, routerEnvironment, cancellationToken);
        var tools = await DiscoverRhinoToolsAsync(client, cancellationToken);
        UpdateToolDiagnostics(routerPath, tools);

        if (tools.Count == 0)
        {
            return Results.Json(CreateExecuteResponse(false, "Rhino MCP is connected, but it returned no callable tools.", false));
        }

        var slot = await EnsureRhinoSlotAsync(client, tools, cancellationToken);
        if (string.IsNullOrWhiteSpace(slot))
        {
            return Results.Json(CreateExecuteResponse(
                false,
                "Rhino MCP router is available, but no active Rhino MCP slot is connected. Keep the current Rhino open and run MCPStart in that Rhino command line, then send the task again.",
                false));
        }

        var localPlan = TryBuildLocalExecutionPlan(request.Message);
        if (localPlan is not null)
        {
            var localExecution = await ExecutePlanAsync(client, tools, localPlan, slot, cancellationToken);
            return Results.Json(CreateExecuteResponse(
                localExecution.Ok,
                localExecution.Message,
                localExecution.Executed,
                localExecution.ToolCalls,
                localExecution.SafetyBlocked));
        }

        if (!string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            var agentResult = await RunToolCallingAgentAsync(
                httpClientFactory.CreateClient(),
                settings,
                client,
                tools,
                request.Message,
                slot,
                cancellationToken);

            if (agentResult.Ok || agentResult.ToolCalls.Count > 0 || !agentResult.CanFallback)
            {
                return Results.Json(CreateExecuteResponse(
                    agentResult.Ok,
                    agentResult.Message,
                    agentResult.ToolCalls.Count > 0,
                    agentResult.ToolCalls,
                    agentResult.SafetyBlocked));
            }
        }

        var planResult = await BuildExecutionPlanAsync(
            httpClientFactory.CreateClient(),
            settings,
            request.Message,
            tools,
            cancellationToken);

        if (!planResult.Ok || planResult.Plan is null)
        {
            return Results.Json(CreateExecuteResponse(false, planResult.Message, false));
        }

        var execution = await ExecutePlanAsync(client, tools, planResult.Plan, slot, cancellationToken);
        var reply = $"{execution.Message}\n\nFallback plan:\n```json\n{PrettyJson(planResult.PlanJson)}\n```";
        return Results.Json(CreateExecuteResponse(execution.Ok, reply, execution.Executed, execution.ToolCalls, execution.SafetyBlocked));
    }
    catch (OperationCanceledException)
    {
        return Results.Json(CreateExecuteResponse(false, "The current Rhino task was stopped.", false));
    }
    catch (Exception ex)
    {
        return Results.Json(CreateExecuteResponse(false, $"Rhino execution failed: {ex.Message}", false));
    }
    finally
    {
        lock (executionStateLock)
        {
            if (ReferenceEquals(activeExecutionCts, executionCts))
            {
                activeExecutionCts = null;
                activeExecutionStartedAt = null;
            }
        }

        executionCts.Dispose();
    }
});

app.MapPost("/plan", async (ChatRequest request, IHttpClientFactory httpClientFactory) =>
{
    if (string.IsNullOrWhiteSpace(request.Message))
    {
        return Results.Json(new ChatResponse("Please enter a Rhino task.", false));
    }

    var routerPath = FindRhinoMcpRouter();
    var tools = new List<McpToolDescriptor>();
    if (routerPath is not null)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await using var client = await CreateRhinoMcpClientAsync(routerPath, CreateRouterEnvironment(), cts.Token);
            tools = await DiscoverRhinoToolsAsync(client, cts.Token);
            UpdateToolDiagnostics(routerPath, tools);
        }
        catch
        {
            // Planning can still fall back to local or static planning.
        }
    }

    var settings = MergeChatSettings(modelSettings, request);
    var planResult = await BuildExecutionPlanAsync(
        httpClientFactory.CreateClient(),
        settings,
        request.Message,
        tools,
        CancellationToken.None);

    if (!planResult.Ok)
    {
        return Results.Json(new ChatResponse(planResult.Message, false));
    }

    return Results.Json(new ChatResponse(
        $"Operation plan:\n```json\n{PrettyJson(planResult.PlanJson)}\n```",
        planResult.Plan?.RequiresConfirmation ?? false));
});

app.Run();

static RuntimeModelSettings MergeSettings(RuntimeModelSettings current, ModelSettingsRequest request)
{
    var provider = NormalizeProvider(request.Provider, current.Provider);
    var baseUrl = NormalizeBaseUrl(request.BaseUrl, provider, current.BaseUrl);
    var model = NormalizeModel(request.Model, provider, current.Model);
    var rememberApiKey = request.RememberApiKey ?? current.RememberApiKey;
    var apiKey = ResolveRequestedApiKey(current, provider, baseUrl, model, request.ApiKey);

    return new RuntimeModelSettings(provider, baseUrl, model, apiKey, rememberApiKey);
}

static RuntimeModelSettings MergeChatSettings(RuntimeModelSettings current, ChatRequest request)
{
    var provider = NormalizeProvider(request.Provider, current.Provider);
    var baseUrl = NormalizeBaseUrl(request.BaseUrl, provider, current.BaseUrl);
    var model = NormalizeModel(request.Model, provider, current.Model);
    var apiKey = ResolveRequestedApiKey(current, provider, baseUrl, model, request.ApiKey);

    return current with
    {
        Provider = provider,
        BaseUrl = baseUrl,
        Model = model,
        ApiKey = apiKey
    };
}

static string ResolveRequestedApiKey(
    RuntimeModelSettings current,
    string provider,
    string baseUrl,
    string model,
    string? requestedApiKey)
{
    if (!string.IsNullOrWhiteSpace(requestedApiKey))
    {
        return NormalizeApiKey(requestedApiKey);
    }

    return string.Equals(provider, current.Provider, StringComparison.OrdinalIgnoreCase) &&
           string.Equals(baseUrl, current.BaseUrl, StringComparison.OrdinalIgnoreCase) &&
           string.Equals(model, current.Model, StringComparison.OrdinalIgnoreCase)
        ? current.ApiKey
        : "";
}

static string NormalizeProvider(string? provider, string fallback)
{
    var value = string.IsNullOrWhiteSpace(provider) ? fallback : provider.Trim().ToLowerInvariant();
    return value switch
    {
        "deepseek" => "deepseek",
        "gemini" => "gemini",
        "relay" or "openai-compatible" or "openai_compatible" or "proxy" => "relay",
        "custom" => "custom",
        _ => "custom"
    };
}

static string NormalizeBaseUrl(string? baseUrl, string provider, string fallback)
{
    if (!string.IsNullOrWhiteSpace(baseUrl))
    {
        return baseUrl.Trim().TrimEnd('/');
    }

    return provider switch
    {
        "deepseek" => DefaultModelBaseUrl,
        "gemini" => GeminiOpenAiBaseUrl,
        _ => string.IsNullOrWhiteSpace(fallback) ? DefaultModelBaseUrl : fallback.Trim().TrimEnd('/')
    };
}

static string NormalizeModel(string? model, string provider, string fallback)
{
    if (!string.IsNullOrWhiteSpace(model))
    {
        return model.Trim();
    }

    return provider switch
    {
        "deepseek" => DefaultModel,
        "gemini" => GeminiDefaultModel,
        _ => string.IsNullOrWhiteSpace(fallback) ? DefaultModel : fallback.Trim()
    };
}

static async Task<TestResponse> TestModelAsync(HttpClient httpClient, RuntimeModelSettings settings, CancellationToken cancellationToken)
{
    try
    {
        var result = await SendChatAsync(httpClient, settings, "Reply with exactly: ok", maxTokens: 32, cancellationToken);
        if (!result.Ok)
        {
            return new TestResponse(false, result.Message);
        }

        return string.IsNullOrWhiteSpace(result.Message)
            ? new TestResponse(false, "The model returned an empty response.")
            : new TestResponse(true, $"Model connected: {result.Message}");
    }
    catch (HttpRequestException ex)
    {
        return new TestResponse(false, $"Network or API connection failed: {ex.Message}");
    }
    catch (TaskCanceledException)
    {
        return new TestResponse(false, "The model request timed out.");
    }
    catch (Exception ex)
    {
        return new TestResponse(false, $"Model test failed: {ex.Message}");
    }
}

async Task<AgentExecutionResult> RunToolCallingAgentAsync(
    HttpClient httpClient,
    RuntimeModelSettings settings,
    McpClient client,
    IReadOnlyList<McpToolDescriptor> tools,
    string userTask,
    string? slot,
    CancellationToken cancellationToken)
{
    if (tools.Count == 0)
    {
        return AgentExecutionResult.Fail("No Rhino MCP tools are available.", canFallback: true);
    }

    var messages = new List<Dictionary<string, object?>>
    {
        new()
        {
            ["role"] = "system",
            ["content"] = string.Join("\n",
                "You are Rhino AI Agent running inside Rhino.",
                "Use the provided Rhino MCP tools to inspect and modify the current Rhino document.",
                "Prefer tool calls over prose. Use run_python with __rhino_doc__ for geometry edits.",
                "Do not access local files, URLs, environment variables, or external processes.",
                "For selected-object tasks, call get_selection first when available.",
                "After changing geometry, verify with list_objects when useful.",
                "When done, give a concise final answer with what changed.")
        },
        new() { ["role"] = "user", ["content"] = userTask }
    };

    var toolCalls = new List<ToolCallLog>();
    var safetyBlocked = false;

    for (var step = 0; step < MaxAgentSteps; step++)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var chat = await SendToolChatAsync(httpClient, settings, messages, tools, cancellationToken);
        if (!chat.Ok)
        {
            return toolCalls.Count == 0
                ? AgentExecutionResult.Fail(chat.Message, canFallback: true)
                : AgentExecutionResult.Fail($"{chat.Message}\n\nExecuted tools:\n{FormatToolCalls(toolCalls)}", toolCalls, safetyBlocked, canFallback: false);
        }

        if (chat.ToolCalls.Count == 0)
        {
            var message = string.IsNullOrWhiteSpace(chat.Message)
                ? $"Done.\n\nExecuted tools:\n{FormatToolCalls(toolCalls)}"
                : $"{chat.Message}\n\nExecuted tools:\n{FormatToolCalls(toolCalls)}";
            return AgentExecutionResult.Success(message, toolCalls, safetyBlocked);
        }

        var assistantMessage = new Dictionary<string, object?>
        {
            ["role"] = "assistant",
            ["content"] = chat.Message ?? ""
        };
        if (chat.RawToolCalls.HasValue)
        {
            assistantMessage["tool_calls"] = chat.RawToolCalls.Value.Clone();
        }

        messages.Add(assistantMessage);

        foreach (var toolCall in chat.ToolCalls)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var execution = await ExecuteToolCallAsync(client, tools, toolCall.Name, toolCall.Arguments, slot, cancellationToken);
            if (execution.SafetyBlocked)
            {
                safetyBlocked = true;
            }

            toolCalls.Add(execution.Log);
            AddRecentToolCall(execution.Log);

            messages.Add(new Dictionary<string, object?>
            {
                ["role"] = "tool",
                ["tool_call_id"] = toolCall.Id,
                ["content"] = execution.ModelContent
            });

            if (!execution.Ok && execution.SafetyBlocked)
            {
                return AgentExecutionResult.Fail(
                    $"Blocked unsafe tool call `{toolCall.Name}`: {execution.ModelContent}",
                    toolCalls,
                    safetyBlocked,
                    canFallback: false);
            }
        }
    }

    return AgentExecutionResult.Success(
        $"Stopped after {MaxAgentSteps} tool-calling steps.\n\nExecuted tools:\n{FormatToolCalls(toolCalls)}",
        toolCalls,
        safetyBlocked);
}

static async Task<ToolChatResult> SendToolChatAsync(
    HttpClient httpClient,
    RuntimeModelSettings settings,
    IReadOnlyList<Dictionary<string, object?>> messages,
    IReadOnlyList<McpToolDescriptor> tools,
    CancellationToken cancellationToken)
{
    try
    {
        var endpointText = BuildChatCompletionsEndpoint(settings);
        if (!Uri.TryCreate(endpointText, UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != Uri.UriSchemeHttps && endpoint.Scheme != Uri.UriSchemeHttp))
        {
            return ToolChatResult.Fail($"Base URL is invalid: {settings.BaseUrl}");
        }

        var apiKey = NormalizeApiKey(settings.ApiKey);
        var apiKeyIssue = ValidateApiKeyForHeader(apiKey);
        if (apiKeyIssue is not null)
        {
            return ToolChatResult.Fail(apiKeyIssue);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        var payload = new Dictionary<string, object?>
        {
            ["model"] = settings.Model,
            ["messages"] = messages,
            ["stream"] = false,
            ["max_tokens"] = 1600,
            ["tools"] = tools.Where(IsModelCallableTool).Select(ToOpenAiToolDefinition).ToArray(),
            ["tool_choice"] = "auto"
        };

        request.Content = new StringContent(JsonSerializer.Serialize(payload, CreateJsonOptions()), Encoding.UTF8, "application/json");
        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestCts.CancelAfter(TimeSpan.FromSeconds(90));
        using var response = await httpClient.SendAsync(request, requestCts.Token);
        var body = await response.Content.ReadAsStringAsync(requestCts.Token);

        if (!response.IsSuccessStatusCode)
        {
            return ToolChatResult.Fail(FormatModelError(response.StatusCode, body, endpointText));
        }

        using var document = JsonDocument.Parse(body);
        var message = document.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message");

        var content = message.TryGetProperty("content", out var contentElement) && contentElement.ValueKind == JsonValueKind.String
            ? contentElement.GetString() ?? ""
            : "";

        var calls = new List<ModelToolCall>();
        JsonElement? rawCalls = null;
        if (message.TryGetProperty("tool_calls", out var toolCallsElement) && toolCallsElement.ValueKind == JsonValueKind.Array)
        {
            rawCalls = toolCallsElement.Clone();
            foreach (var call in toolCallsElement.EnumerateArray())
            {
                var id = ReadStringProperty(call, "id");
                if (!call.TryGetProperty("function", out var function))
                {
                    continue;
                }

                var name = ReadStringProperty(function, "name");
                var argumentsJson = ReadStringProperty(function, "arguments");
                var arguments = ParseToolArguments(argumentsJson);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    calls.Add(new ModelToolCall(string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id, name, arguments));
                }
            }
        }

        return ToolChatResult.Success(content, calls, rawCalls);
    }
    catch (TaskCanceledException)
    {
        return ToolChatResult.Fail("The model request timed out.");
    }
    catch (Exception ex)
    {
        return ToolChatResult.Fail($"Tool-calling request failed: {ex.Message}");
    }
}

static Dictionary<string, object?> ToOpenAiToolDefinition(McpToolDescriptor tool)
{
    var schema = ParseJsonElementOrDefault(tool.InputSchemaJson, DefaultObjectSchema());
    return new Dictionary<string, object?>
    {
        ["type"] = "function",
        ["function"] = new Dictionary<string, object?>
        {
            ["name"] = tool.Name,
            ["description"] = string.IsNullOrWhiteSpace(tool.Description) ? $"Call Rhino MCP tool {tool.Name}." : tool.Description,
            ["parameters"] = schema
        }
    };
}

static bool IsModelCallableTool(McpToolDescriptor tool) =>
    !IsBlockedTool(tool.Name);

static bool IsBlockedTool(string tool) =>
    new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "open_doc",
        "save_doc",
        "close_doc",
        "close_slot",
        "spawn_slot"
    }.Contains(tool);

static async Task<PlanBuildResult> BuildExecutionPlanAsync(
    HttpClient httpClient,
    RuntimeModelSettings settings,
    string userTask,
    IReadOnlyList<McpToolDescriptor> availableTools,
    CancellationToken cancellationToken)
{
    var localPlan = TryBuildLocalExecutionPlan(userTask);
    if (localPlan is not null)
    {
        var localJson = JsonSerializer.Serialize(localPlan, CreateJsonOptions());
        return new PlanBuildResult(true, "Recognized as a local Rhino template task.", localPlan, localJson);
    }

    if (string.IsNullOrWhiteSpace(settings.ApiKey))
    {
        return new PlanBuildResult(false, "Please enter an API key, or try a supported local template such as listing objects or scaling selected objects.", null, "");
    }

    var callableTools = availableTools.Where(IsModelCallableTool).ToArray();
    var toolsText = callableTools.Length == 0
        ? "No live MCP tools were discovered. Prefer run_python, list_objects, get_selection, and run_command only if available."
        : string.Join("\n", callableTools.Select(tool => $"- {tool.Name}: {tool.Description} schema={tool.InputSchemaJson}"));

    var prompt = string.Join("\n",
        "Convert the user's Rhino task into a safe Rhino MCP tool-call plan.",
        "Return JSON only. Do not use Markdown.",
        "Only use tools from this live MCP list:",
        toolsText,
        "Do not use open_doc, save_doc, close_doc, close_slot, or spawn_slot.",
        "Do not access local files, URLs, environment variables, or external processes.",
        "For geometry edits, prefer run_python with __rhino_doc__.",
        "JSON format:",
        "{",
        "  \"summary\": \"one sentence\",",
        "  \"requiresConfirmation\": false,",
        "  \"operations\": [",
        "    { \"tool\": \"list_objects\", \"note\": \"inspect objects\", \"arguments\": { \"limit\": 100 } }",
        "  ],",
        "  \"safetyNote\": \"no file/network/env/process access\"",
        "}",
        "",
        $"User task: {userTask}");

    var result = await SendChatAsync(httpClient, settings, prompt, maxTokens: 1600, cancellationToken);
    if (!result.Ok)
    {
        return new PlanBuildResult(false, result.Message, null, "");
    }

    var json = ExtractJsonObject(result.Message);
    var plan = ParseExecutionPlan(json);
    if (plan is null)
    {
        return new PlanBuildResult(false, $"The model did not return a parseable execution plan:\n\n{result.Message}", null, json);
    }

    return new PlanBuildResult(true, "Generated fallback plan.", plan, json);
}

static ExecutionPlan? TryBuildLocalExecutionPlan(string userTask)
{
    if (TryBuildListObjectsPlan(userTask, out var listPlan))
    {
        return listPlan;
    }

    if (TryBuildScaleSelectionPlan(userTask, out var scalePlan))
    {
        return scalePlan;
    }

    return null;
}

static bool TryBuildListObjectsPlan(string userTask, out ExecutionPlan? plan)
{
    plan = null;
    if (!Regex.IsMatch(userTask, @"\b(list|show|inspect)\b", RegexOptions.IgnoreCase) &&
        !Regex.IsMatch(userTask, @"\u5217\u51fa|\u67e5\u770b|\u68c0\u67e5"))
    {
        return false;
    }

    if (!Regex.IsMatch(userTask, @"object|objects|geometry|\u7269\u4f53|\u5bf9\u8c61|\u51e0\u4f55", RegexOptions.IgnoreCase))
    {
        return false;
    }

    plan = new ExecutionPlan(
        "List current Rhino document objects.",
        RequiresConfirmation: false,
        Operations:
        [
            new ExecutionOperation
            {
                Tool = "list_objects",
                Note = "List document objects",
                Arguments = new Dictionary<string, object?> { ["limit"] = 100 }
            }
        ],
        SafetyNote: "Read-only query.");
    return true;
}

static bool TryBuildScaleSelectionPlan(string userTask, out ExecutionPlan? plan)
{
    plan = null;
    if (!Regex.IsMatch(userTask, @"scale|resize|enlarge|shrink|\u653e\u5927|\u7f29\u5c0f|\u7f29\u653e", RegexOptions.IgnoreCase))
    {
        return false;
    }

    if (!Regex.IsMatch(userTask, @"selected|selection|\u9009\u4e2d|\u5df2\u9009", RegexOptions.IgnoreCase))
    {
        return false;
    }

    var factor = 2.0;
    var match = Regex.Match(userTask, @"(?<factor>\d+(?:\.\d+)?)\s*(?:x|times|\u500d)", RegexOptions.IgnoreCase);
    if (match.Success)
    {
        factor = ParseInvariantDouble(match.Groups["factor"].Value);
    }

    plan = new ExecutionPlan(
        $"Scale selected objects by {factor:g}.",
        RequiresConfirmation: false,
        Operations:
        [
            new ExecutionOperation
            {
                Tool = "run_python",
                Note = $"Scale selected objects by {factor:g}",
                Arguments = new Dictionary<string, object?>
                {
                    ["script"] = BuildScaleSelectionPython(factor)
                }
            },
            new ExecutionOperation
            {
                Tool = "list_objects",
                Note = "Verify document after scaling",
                Arguments = new Dictionary<string, object?> { ["limit"] = 100 }
            }
        ],
        SafetyNote: "Only transforms selected Rhino document objects.");
    return true;
}

static double ParseInvariantDouble(string value) =>
    double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

static ExecutionPlan? ParseExecutionPlan(string json)
{
    try
    {
        var plan = JsonSerializer.Deserialize<ExecutionPlan>(json, CreateJsonOptions());
        if (plan is null)
        {
            return null;
        }

        var operations = plan.Operations
            .Select(NormalizeOperation)
            .Where(op => !string.IsNullOrWhiteSpace(op.Tool))
            .Take(8)
            .ToList();

        return plan with
        {
            Summary = string.IsNullOrWhiteSpace(plan.Summary) ? "Run Rhino modeling operations." : plan.Summary,
            Operations = operations,
            SafetyNote = string.IsNullOrWhiteSpace(plan.SafetyNote) ? "Blocked file, network, environment, and process access." : plan.SafetyNote
        };
    }
    catch
    {
        return null;
    }
}

static ExecutionOperation NormalizeOperation(ExecutionOperation operation)
{
    var tool = string.IsNullOrWhiteSpace(operation.Tool)
        ? operation.Type
        : operation.Tool;

    return new ExecutionOperation
    {
        Tool = tool?.Trim(),
        Note = operation.Note,
        Arguments = NormalizeArguments(operation.Arguments)
    };
}

static Dictionary<string, object?> NormalizeArguments(Dictionary<string, object?>? arguments)
{
    if (arguments is null)
    {
        return [];
    }

    var normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
    foreach (var pair in arguments)
    {
        normalized[pair.Key] = NormalizeJsonValue(pair.Value);
    }

    return normalized;
}

static object? NormalizeJsonValue(object? value)
{
    if (value is JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject()
                .ToDictionary(property => property.Name, property => NormalizeJsonValue(property.Value), StringComparer.OrdinalIgnoreCase),
            JsonValueKind.Array => element.EnumerateArray().Select(item => NormalizeJsonValue(item)).ToArray(),
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.TryGetInt64(out var longValue) ? longValue : element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => element.ToString()
        };
    }

    return value;
}

async Task<PlanExecutionResult> ExecutePlanAsync(
    McpClient client,
    IReadOnlyList<McpToolDescriptor> tools,
    ExecutionPlan plan,
    string? slot,
    CancellationToken cancellationToken)
{
    if (plan.Operations.Count == 0)
    {
        return PlanExecutionResult.Fail("No executable Rhino MCP operations were found.", [], false);
    }

    var executed = new List<string>();
    var logs = new List<ToolCallLog>();
    var safetyBlocked = false;

    foreach (var operation in plan.Operations.Take(6))
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(operation.Tool))
        {
            continue;
        }

        var execution = await ExecuteToolCallAsync(client, tools, operation.Tool, operation.Arguments ?? [], slot, cancellationToken);
        logs.Add(execution.Log);
        AddRecentToolCall(execution.Log);
        safetyBlocked |= execution.SafetyBlocked;

        if (!execution.Ok)
        {
            return new PlanExecutionResult(false, $"{operation.Tool} failed: {execution.ModelContent}", logs.Count > 1, logs, safetyBlocked);
        }

        executed.Add(string.Join(
            "\n",
            $"Called `{operation.Tool}`.",
            string.IsNullOrWhiteSpace(operation.Note) ? "" : $"Note: {operation.Note}",
            $"Result: {SummarizeBody(execution.ModelContent)}"));
    }

    var reply = string.Join(
        "\n\n",
        $"Executed: {plan.Summary}",
        string.Join("\n\n", executed),
        $"Safety: {plan.SafetyNote}");

    return new PlanExecutionResult(true, reply, logs.Count > 0, logs, safetyBlocked);
}

static async Task<ToolExecutionResult> ExecuteToolCallAsync(
    McpClient client,
    IReadOnlyList<McpToolDescriptor> tools,
    string toolName,
    IReadOnlyDictionary<string, object?> arguments,
    string? slot,
    CancellationToken cancellationToken)
{
    var tool = tools.FirstOrDefault(candidate => string.Equals(candidate.Name, toolName, StringComparison.OrdinalIgnoreCase));
    if (tool is null)
    {
        var log = new ToolCallLog(toolName, "{}", "failed", "Tool is not exposed by the current Rhino MCP server.", DateTimeOffset.Now);
        return new ToolExecutionResult(false, "Tool is not exposed by the current Rhino MCP server.", log, false);
    }

    var normalized = new Dictionary<string, object?>(NormalizeArguments(new Dictionary<string, object?>(arguments, StringComparer.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);
    if (!string.IsNullOrWhiteSpace(slot) &&
        !normalized.ContainsKey("slot") &&
        !string.Equals(toolName, "list_slots", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(toolName, "spawn_slot", StringComparison.OrdinalIgnoreCase))
    {
        normalized["slot"] = slot;
    }

    var operation = new ExecutionOperation { Tool = tool.Name, Arguments = normalized };
    var safety = ValidateMcpOperation(operation);
    if (!safety.Ok)
    {
        var args = JsonSerializer.Serialize(normalized, CreateJsonOptions());
        var log = new ToolCallLog(tool.Name, SummarizeBody(args), "blocked", safety.Message, DateTimeOffset.Now);
        return new ToolExecutionResult(false, safety.Message, log, true);
    }

    try
    {
        var raw = await CallRhinoMcpToolAsync(client, tool.Name, normalized, cancellationToken);
        var parsed = ParseRhinoToolResult(raw);
        var args = JsonSerializer.Serialize(normalized, CreateJsonOptions());
        if (!parsed.Ok)
        {
            var log = new ToolCallLog(tool.Name, SummarizeBody(args), "failed", parsed.ErrorMessage, DateTimeOffset.Now);
            return new ToolExecutionResult(false, parsed.ErrorMessage, log, false);
        }

        var error = ExtractJsonStringProperty(parsed.PayloadJson, "error");
        if (!string.IsNullOrWhiteSpace(error))
        {
            var log = new ToolCallLog(tool.Name, SummarizeBody(args), "failed", error, DateTimeOffset.Now);
            return new ToolExecutionResult(false, error, log, false);
        }

        var logOk = new ToolCallLog(tool.Name, SummarizeBody(args), "ok", SummarizeBody(parsed.PayloadJson), DateTimeOffset.Now);
        return new ToolExecutionResult(true, parsed.PayloadJson, logOk, false);
    }
    catch (Exception ex)
    {
        var args = JsonSerializer.Serialize(normalized, CreateJsonOptions());
        var log = new ToolCallLog(tool.Name, SummarizeBody(args), "failed", ex.Message, DateTimeOffset.Now);
        return new ToolExecutionResult(false, ex.Message, log, false);
    }
}

static async Task<OperationExecutionResult> EnsureRhinoReadyAsync(
    McpClient client,
    IReadOnlyList<McpToolDescriptor> tools,
    string? slot,
    CancellationToken cancellationToken)
{
    if (!HasTool(tools, "list_objects"))
    {
        return OperationExecutionResult.Success("Rhino MCP is connected. list_objects is not exposed, so document readiness was not verified.");
    }

    var args = new Dictionary<string, object?> { ["limit"] = 5 };
    if (!string.IsNullOrWhiteSpace(slot))
    {
        args["slot"] = slot;
    }

    var raw = await CallRhinoMcpToolAsync(client, "list_objects", args, cancellationToken);
    var parsed = ParseRhinoToolResult(raw);
    if (!parsed.Ok)
    {
        return OperationExecutionResult.Fail($"Rhino MCP is reachable, but Rhino document access failed: {parsed.ErrorMessage}");
    }

    return OperationExecutionResult.Success($"Rhino MCP can operate the document. list_objects returned:\n```json\n{PrettyJson(parsed.PayloadJson)}\n```");
}

async Task<string?> EnsureRhinoSlotAsync(
    McpClient client,
    IReadOnlyList<McpToolDescriptor> tools,
    CancellationToken cancellationToken)
{
    if (!HasTool(tools, "list_slots"))
    {
        UpdateSlotStatus("slot tools unavailable");
        return null;
    }

    var listRaw = await CallRhinoMcpToolAsync(client, "list_slots", new Dictionary<string, object?>(), cancellationToken);
    var listResult = ParseRhinoToolResult(listRaw);
    if (listResult.Ok)
    {
        var existing = ExtractFirstSlotId(listResult.PayloadJson);
        if (!string.IsNullOrWhiteSpace(existing))
        {
            UpdateSlotStatus($"connected: {existing}");
            return existing;
        }
    }

    UpdateSlotStatus("no active Rhino MCP slot");
    return null;
}

static string? ExtractFirstSlotId(string payloadJson)
{
    try
    {
        using var document = JsonDocument.Parse(payloadJson);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
        {
            return ReadSlotId(root[0]);
        }

        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("slots", out var slots) && slots.ValueKind == JsonValueKind.Array && slots.GetArrayLength() > 0)
            {
                return ReadSlotId(slots[0]);
            }

            return ReadSlotId(root);
        }
    }
    catch
    {
        return null;
    }

    return null;
}

static string? ReadSlotId(JsonElement element)
{
    foreach (var name in new[] { "slotId", "slot", "id", "name" })
    {
        if (element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String)
        {
            return property.GetString();
        }
    }

    return null;
}

static OperationExecutionResult ValidateMcpOperation(ExecutionOperation operation)
{
    var tool = operation.Tool ?? "";
    if (IsBlockedTool(tool))
    {
        return OperationExecutionResult.Fail($"Blocked `{tool}` because it can open, save, close, or terminate documents/sessions.");
    }

    var guardedTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "run_python",
        "run_csharp",
        "run_command"
    };

    if (guardedTools.Contains(tool))
    {
        foreach (var text in EnumerateArgumentStrings(operation.Arguments ?? []))
        {
            var issue = FindBlockedScriptRisk(text);
            if (issue is not null)
            {
                return OperationExecutionResult.Fail($"{issue}. Please operate only the current Rhino document.");
            }
        }
    }

    return OperationExecutionResult.Success("");
}

static IEnumerable<string> EnumerateArgumentStrings(object? value)
{
    switch (value)
    {
        case null:
            yield break;
        case string text:
            yield return text;
            yield break;
        case JsonElement element:
            if (element.ValueKind == JsonValueKind.String)
            {
                yield return element.GetString() ?? "";
            }
            else if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    foreach (var nested in EnumerateArgumentStrings(property.Value))
                    {
                        yield return nested;
                    }
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                {
                    foreach (var nested in EnumerateArgumentStrings(item))
                    {
                        yield return nested;
                    }
                }
            }
            yield break;
        case IDictionary<string, object?> dictionary:
            foreach (var pair in dictionary)
            {
                foreach (var nested in EnumerateArgumentStrings(pair.Value))
                {
                    yield return nested;
                }
            }
            yield break;
        case System.Collections.IEnumerable enumerable when value is not string:
            foreach (var item in enumerable)
            {
                foreach (var nested in EnumerateArgumentStrings(item))
                {
                    yield return nested;
                }
            }
            yield break;
    }
}

static string? FindBlockedScriptRisk(string text)
{
    var checks = new (string Pattern, string Message)[]
    {
        (@"\b(open|file|remove|unlink|rmdir|mkdir|makedirs|rename|replace)\s*\(", "Script contains file read/write/delete calls"),
        (@"(?-i:\b(os|System\.IO|File|Directory|Path|shutil)\s*\.)", "Script contains file-system access"),
        (@"\b(requests|urllib|socket|httpx|WebClient|HttpClient)\b", "Script contains network access"),
        (@"\b(environ|GetEnvironmentVariable|getenv)\b", "Script contains environment-variable access"),
        (@"\b(subprocess|Popen|Process\.Start|os\.system|Start-Process|cmd\.exe|powershell)\b", "Script contains external process or shell access"),
        (@"(?<![A-Za-z0-9_])[A-Za-z]:[\\/][^""'\s]+", "Script contains a local absolute path"),
        (@"\\\\[^""'\s]+", "Script contains a UNC network path"),
        (@"https?://", "Script contains a network URL")
    };

    foreach (var check in checks)
    {
        if (Regex.IsMatch(text, check.Pattern, RegexOptions.IgnoreCase))
        {
            return check.Message;
        }
    }

    return null;
}

static string BuildScaleSelectionPython(double factor)
{
    return string.Join("\n",
        "import json",
        "import Rhino",
        "from Rhino.Geometry import BoundingBox, Transform",
        "",
        "doc = __rhino_doc__",
        $"factor = {ToPythonDouble(factor)}",
        "selected = list(doc.Objects.GetSelectedObjects(False, False))",
        "if not selected:",
        "    print(json.dumps({'scaled': False, 'error': 'No objects are selected.'}, ensure_ascii=False))",
        "else:",
        "    bbox = BoundingBox.Empty",
        "    ids = []",
        "    for obj in selected:",
        "        ids.append(str(obj.Id))",
        "        bbox.Union(obj.Geometry.GetBoundingBox(True))",
        "    center = bbox.Center",
        "    xform = Transform.Scale(center, factor)",
        "    count = 0",
        "    for obj in selected:",
        "        if doc.Objects.Transform(obj.Id, xform, True):",
        "            count += 1",
        "    doc.Views.Redraw()",
        "    print(json.dumps({'scaled': True, 'factor': factor, 'count': count, 'ids': ids}, ensure_ascii=False))");
}

static string ToPythonDouble(double value) =>
    value.ToString("G17", System.Globalization.CultureInfo.InvariantCulture);

static async Task<List<McpToolDescriptor>> DiscoverRhinoToolsAsync(McpClient client, CancellationToken cancellationToken)
{
    var tools = await client.ListToolsAsync(cancellationToken: cancellationToken);
    return tools
        .Select(tool => new McpToolDescriptor(
            Name: tool.Name,
            Description: tool.Description ?? "",
            InputSchemaJson: NormalizeSchemaJson(JsonSerializer.Serialize(tool.ProtocolTool.InputSchema, CreateJsonOptions()))))
        .OrderBy(tool => tool.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();
}

static bool HasTool(IReadOnlyList<McpToolDescriptor> tools, string name) =>
    tools.Any(tool => string.Equals(tool.Name, name, StringComparison.OrdinalIgnoreCase));

static RhinoToolResult ParseRhinoToolResult(string raw)
{
    try
    {
        var text = ExtractFirstTextBlock(raw) ?? raw;
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;

        if (root.TryGetProperty("error", out var errorElement) &&
            errorElement.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
        {
            var code = ReadStringProperty(errorElement, "code");
            var message = ReadStringProperty(errorElement, "message");
            return RhinoToolResult.Fail(string.IsNullOrWhiteSpace(code) ? message : $"{code}: {message}", "", null);
        }

        var payloadJson = root.TryGetProperty("payload", out var payload)
            ? payload.GetRawText()
            : root.GetRawText();

        string? autoSlotId = null;
        if (root.TryGetProperty("autoSpawnedSlot", out var slot) && slot.ValueKind == JsonValueKind.Object)
        {
            autoSlotId = ReadStringProperty(slot, "slotId");
        }

        return RhinoToolResult.Success(payloadJson, autoSlotId);
    }
    catch (Exception ex)
    {
        return RhinoToolResult.Fail($"Could not parse Rhino MCP result: {ex.Message}", raw, null);
    }
}

static string? ExtractFirstTextBlock(string raw)
{
    using var document = JsonDocument.Parse(raw);
    var root = document.RootElement;
    if (!root.TryGetProperty("content", out var content) ||
        content.ValueKind != JsonValueKind.Array ||
        content.GetArrayLength() == 0)
    {
        return null;
    }

    var first = content[0];
    return first.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String
        ? text.GetString()
        : null;
}

static string ExtractJsonObject(string text)
{
    var trimmed = text.Trim();
    if (trimmed.StartsWith("```", StringComparison.Ordinal))
    {
        trimmed = Regex.Replace(trimmed, @"^```(?:json)?\s*", "", RegexOptions.IgnoreCase).Trim();
        trimmed = Regex.Replace(trimmed, @"\s*```$", "").Trim();
    }

    var first = trimmed.IndexOf('{');
    var last = trimmed.LastIndexOf('}');
    return first >= 0 && last > first
        ? trimmed[first..(last + 1)]
        : trimmed;
}

static string PrettyJson(string json)
{
    if (string.IsNullOrWhiteSpace(json))
    {
        return "";
    }

    try
    {
        using var document = JsonDocument.Parse(json);
        return JsonSerializer.Serialize(document.RootElement, new JsonSerializerOptions { WriteIndented = true });
    }
    catch
    {
        return json;
    }
}

static string? ExtractJsonStringProperty(string json, string propertyName)
{
    try
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty(propertyName, out var property) && property.ValueKind != JsonValueKind.Null
            ? property.ToString()
            : null;
    }
    catch
    {
        return null;
    }
}

static string ReadStringProperty(JsonElement element, string propertyName) =>
    element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
        ? value.GetString() ?? ""
        : "";

static JsonElement ParseJsonElementOrDefault(string json, string fallbackJson)
{
    try
    {
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? fallbackJson : json).RootElement.Clone();
    }
    catch
    {
        return JsonDocument.Parse(fallbackJson).RootElement.Clone();
    }
}

static string NormalizeSchemaJson(string? schemaJson)
{
    if (string.IsNullOrWhiteSpace(schemaJson) || schemaJson == "null")
    {
        return DefaultObjectSchema();
    }

    try
    {
        using var document = JsonDocument.Parse(schemaJson);
        if (document.RootElement.ValueKind == JsonValueKind.Object)
        {
            return document.RootElement.GetRawText();
        }
    }
    catch
    {
        // Use the default schema below.
    }

    return DefaultObjectSchema();
}

static string DefaultObjectSchema() => "{\"type\":\"object\",\"properties\":{}}";

static Dictionary<string, object?> ParseToolArguments(string argumentsJson)
{
    if (string.IsNullOrWhiteSpace(argumentsJson))
    {
        return [];
    }

    try
    {
        var parsed = JsonSerializer.Deserialize<Dictionary<string, object?>>(argumentsJson, CreateJsonOptions());
        return NormalizeArguments(parsed);
    }
    catch
    {
        return [];
    }
}

static JsonSerializerOptions CreateJsonOptions() =>
    new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

static async Task<ModelCallResult> SendChatAsync(
    HttpClient httpClient,
    RuntimeModelSettings settings,
    string message,
    int maxTokens,
    CancellationToken cancellationToken)
{
    try
    {
        var endpointText = BuildChatCompletionsEndpoint(settings);
        if (!Uri.TryCreate(endpointText, UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != Uri.UriSchemeHttps && endpoint.Scheme != Uri.UriSchemeHttp))
        {
            return ModelCallResult.Fail($"Base URL is invalid: {settings.BaseUrl}");
        }

        var apiKey = NormalizeApiKey(settings.ApiKey);
        var apiKeyIssue = ValidateApiKeyForHeader(apiKey);
        if (apiKeyIssue is not null)
        {
            return ModelCallResult.Fail(apiKeyIssue);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        var payload = new Dictionary<string, object?>
        {
            ["model"] = settings.Model,
            ["messages"] = new[]
            {
                new { role = "system", content = "You are Rhino AI Agent. Reply concisely and use actionable language." },
                new { role = "user", content = message }
            },
            ["stream"] = false,
            ["max_tokens"] = maxTokens
        };

        request.Content = new StringContent(JsonSerializer.Serialize(payload, CreateJsonOptions()), Encoding.UTF8, "application/json");

        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestCts.CancelAfter(TimeSpan.FromSeconds(60));
        using var response = await httpClient.SendAsync(request, requestCts.Token);
        var body = await response.Content.ReadAsStringAsync(requestCts.Token);

        if (!response.IsSuccessStatusCode)
        {
            return ModelCallResult.Fail(FormatModelError(response.StatusCode, body, endpointText));
        }

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (root.TryGetProperty("choices", out var choices) &&
            choices.ValueKind == JsonValueKind.Array &&
            choices.GetArrayLength() > 0 &&
            choices[0].TryGetProperty("message", out var messageElement) &&
            messageElement.TryGetProperty("content", out var contentElement))
        {
            return ModelCallResult.Success(contentElement.GetString() ?? "");
        }

        return ModelCallResult.Fail($"Unexpected model response: {SummarizeBody(body)}");
    }
    catch (HttpRequestException ex)
    {
        return ModelCallResult.Fail($"Network or API connection failed: {ex.Message}");
    }
    catch (TaskCanceledException)
    {
        return ModelCallResult.Fail("The model request timed out.");
    }
    catch (JsonException ex)
    {
        return ModelCallResult.Fail($"The model returned invalid JSON: {ex.Message}");
    }
    catch (Exception ex)
    {
        return ModelCallResult.Fail($"The model request failed: {ex.Message}");
    }
}

static string FormatModelError(HttpStatusCode statusCode, string body, string endpointText)
{
    var hint = statusCode switch
    {
        HttpStatusCode.BadRequest => "Request format is invalid.",
        HttpStatusCode.Unauthorized => "API key is invalid or not active.",
        HttpStatusCode.PaymentRequired => "Account balance may be insufficient.",
        (HttpStatusCode)422 => "Model name or request parameters may be invalid.",
        (HttpStatusCode)429 => "Rate limit reached.",
        HttpStatusCode.InternalServerError or HttpStatusCode.ServiceUnavailable => "Model service is temporarily unavailable.",
        _ => "The API returned an error."
    };

    return $"Model request failed: HTTP {(int)statusCode}. {hint} Request URL: {endpointText}. Service response: {SummarizeBody(body)}";
}

static string SummarizeBody(string body)
{
    if (string.IsNullOrWhiteSpace(body))
    {
        return "";
    }

    return body.Length <= 700 ? body : $"{body[..700]}...";
}

static string FormatToolCalls(IReadOnlyList<ToolCallLog> calls)
{
    if (calls.Count == 0)
    {
        return "No tools were called.";
    }

    return string.Join("\n", calls.Select(call => $"- {call.Tool}: {call.Status} - {call.ResultSummary}"));
}

static ExecuteResponse CreateExecuteResponse(
    bool ok,
    string reply,
    bool executed,
    IReadOnlyList<ToolCallLog>? toolCalls = null,
    bool safetyBlocked = false)
{
    var calls = toolCalls ?? Array.Empty<ToolCallLog>();
    var friendlyReply = BuildFriendlyExecutionReply(ok, reply, executed, calls, safetyBlocked);
    return new ExecuteResponse(ok, reply, executed, calls, safetyBlocked, friendlyReply, reply);
}

static string BuildFriendlyExecutionReply(
    bool ok,
    string rawReply,
    bool executed,
    IReadOnlyList<ToolCallLog> toolCalls,
    bool safetyBlocked)
{
    var lines = new List<string>();
    if (toolCalls.Count > 0)
    {
        foreach (var call in toolCalls)
        {
            lines.Add(DescribeToolCallForBeginner(call));
        }
    }
    else if (!executed)
    {
        lines.Add(TranslatePlainExecutionMessage(rawReply));
    }

    if (safetyBlocked)
    {
        lines.Add("其中有一步被安全规则拦住了：它可能会打开、保存、关闭文件，或者影响当前 Rhino 之外的内容，所以我没有继续执行这一步。");
    }

    if (toolCalls.Count > 0)
    {
        var failed = toolCalls.FirstOrDefault(call =>
            string.Equals(call.Status, "failed", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(call.Status, "blocked", StringComparison.OrdinalIgnoreCase));
        if (failed is not null)
        {
            lines.Add($"最后没有完全完成，因为 `{failed.Tool}` 这一步失败了：{ExplainErrorForBeginner(failed.ResultSummary)}");
        }
        else if (ok)
        {
            lines.Add("最后任务已经执行完了，我也把原始执行记录放在下面，方便你需要时再展开查看。");
        }
    }
    else if (ok)
    {
        lines.Add("这次没有调用 Rhino 工具，模型只返回了文字说明。");
    }

    var cleaned = lines
        .Select(line => line.Trim())
        .Where(line => !string.IsNullOrWhiteSpace(line))
        .Distinct()
        .ToArray();

    return cleaned.Length == 0 ? TranslatePlainExecutionMessage(rawReply) : string.Join("\n", cleaned);
}

static string DescribeToolCallForBeginner(ToolCallLog call)
{
    var action = call.Tool switch
    {
        "list_objects" => "我先扫描场景里的物体，读取对象列表和基础信息。",
        "get_selection" => "我先查看当前 Rhino 里选中了哪些对象。",
        "list_slots" => "我先检查当前 Rhino 有没有和 MCP 连接上。",
        "run_python" => "然后我运行了一段 Rhino 脚本，用来创建、修改或检查模型。",
        "run_csharp" => "然后我运行了一段 Rhino C# 脚本，用来创建、修改或检查模型。",
        "run_command" => "然后我执行了一条 Rhino 命令。",
        _ => $"然后我调用了 Rhino 工具 `{call.Tool}`。"
    };

    if (string.Equals(call.Status, "ok", StringComparison.OrdinalIgnoreCase))
    {
        return $"{action} 这一步成功了。{DescribeResultForBeginner(call)}";
    }

    if (string.Equals(call.Status, "blocked", StringComparison.OrdinalIgnoreCase))
    {
        return $"{action} 但这一步被安全规则拦住了：{ExplainErrorForBeginner(call.ResultSummary)}";
    }

    return $"{action} 但这一步报错了：{ExplainErrorForBeginner(call.ResultSummary)}";
}

static string DescribeResultForBeginner(ToolCallLog call)
{
    if (string.IsNullOrWhiteSpace(call.ResultSummary))
    {
        return "";
    }

    var result = call.ResultSummary.Trim();
    if (string.Equals(call.Tool, "list_objects", StringComparison.OrdinalIgnoreCase))
    {
        var count = TryExtractJsonNumber(result, "count") ?? TryExtractJsonArrayLength(result, "objects");
        return count is null ? "我拿到了当前场景对象信息。" : $"我看到场景里大约有 {count} 个对象。";
    }

    if (string.Equals(call.Tool, "get_selection", StringComparison.OrdinalIgnoreCase))
    {
        var count = TryExtractJsonNumber(result, "count") ?? TryExtractJsonArrayLength(result, "objects");
        return count is null ? "我拿到了当前选择信息。" : $"当前大约选中了 {count} 个对象。";
    }

    if (string.Equals(call.Tool, "run_python", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(call.Tool, "run_csharp", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(call.Tool, "run_command", StringComparison.OrdinalIgnoreCase))
    {
        return "Rhino 已经返回了执行结果。";
    }

    return "";
}

static string TranslatePlainExecutionMessage(string message)
{
    if (string.IsNullOrWhiteSpace(message))
    {
        return "这次没有拿到明确的执行结果。";
    }

    var clean = StripCodeFences(message).Trim();
    if (clean.Contains("MCPStart", StringComparison.OrdinalIgnoreCase) ||
        clean.Contains("no active Rhino MCP slot", StringComparison.OrdinalIgnoreCase))
    {
        return "现在 Rhino MCP 还没有连到当前这个 Rhino 窗口。请保持当前 Rhino 打开，在 Rhino 命令行里运行 `MCPStart`，然后再试一次。";
    }

    if (clean.Contains("router was not found", StringComparison.OrdinalIgnoreCase))
    {
        return "我没有找到 Rhino MCP 的连接程序，所以现在还不能控制 Rhino。需要先确认 Rhino-MCP-Platform 已经安装好。";
    }

    if (clean.Contains("API key", StringComparison.OrdinalIgnoreCase))
    {
        return "这次主要卡在模型 API Key 或模型连接设置上。请检查 API Key、Base URL 和模型名。";
    }

    if (clean.Contains("stopped", StringComparison.OrdinalIgnoreCase) ||
        clean.Contains("cancel", StringComparison.OrdinalIgnoreCase))
    {
        return "这次任务已经停止，没有继续修改模型。";
    }

    return clean.Length <= 500 ? clean : $"{clean[..500]}...";
}

static string ExplainErrorForBeginner(string error)
{
    if (string.IsNullOrWhiteSpace(error))
    {
        return "Rhino 没有返回更详细的错误原因。";
    }

    var clean = StripCodeFences(error).Trim();
    if ((clean.Contains("Brep", StringComparison.OrdinalIgnoreCase) ||
         clean.Contains("Rhino.Geometry.Brep", StringComparison.OrdinalIgnoreCase)) &&
        (clean.Contains("len(", StringComparison.OrdinalIgnoreCase) ||
         clean.Contains("has no len", StringComparison.OrdinalIgnoreCase) ||
         clean.Contains("object of type", StringComparison.OrdinalIgnoreCase)))
    {
        return "脚本里把一个 Rhino 的三维实体（Brep）当成列表/数组用了，想读取它的长度，但 Brep 本身没有“长度”这个用法。";
    }

    if (clean.Contains("not connected", StringComparison.OrdinalIgnoreCase) ||
        clean.Contains("no active", StringComparison.OrdinalIgnoreCase) ||
        clean.Contains("slot", StringComparison.OrdinalIgnoreCase))
    {
        return "当前 Rhino 窗口还没有和 MCP 正式连上，需要在 Rhino 命令行运行 `MCPStart` 后再试。";
    }

    if (clean.Contains("SyntaxError", StringComparison.OrdinalIgnoreCase))
    {
        return "脚本语法写错了，Rhino 没有执行这段脚本。";
    }

    if (clean.Contains("NameError", StringComparison.OrdinalIgnoreCase))
    {
        return "脚本里用了一个没有定义过的名字，所以 Rhino 无法继续执行。";
    }

    if (clean.Contains("TypeError", StringComparison.OrdinalIgnoreCase))
    {
        return "脚本里某个对象类型用错了，例如把几何体、数字或列表混在了不合适的位置。";
    }

    return clean.Length <= 500 ? clean : $"{clean[..500]}...";
}

static string StripCodeFences(string text) =>
    Regex.Replace(text, "```[a-zA-Z0-9_-]*\\s*|```", "").Trim();

static int? TryExtractJsonNumber(string text, string propertyName)
{
    try
    {
        using var document = JsonDocument.Parse(text);
        if (TryFindJsonProperty(document.RootElement, propertyName, out var property) &&
            property.ValueKind == JsonValueKind.Number &&
            property.TryGetInt32(out var value))
        {
            return value;
        }
    }
    catch
    {
        return null;
    }

    return null;
}

static int? TryExtractJsonArrayLength(string text, string propertyName)
{
    try
    {
        using var document = JsonDocument.Parse(text);
        if (TryFindJsonProperty(document.RootElement, propertyName, out var property) &&
            property.ValueKind == JsonValueKind.Array)
        {
            return property.GetArrayLength();
        }
    }
    catch
    {
        return null;
    }

    return null;
}

static bool TryFindJsonProperty(JsonElement element, string propertyName, out JsonElement property)
{
    if (element.ValueKind == JsonValueKind.Object)
    {
        if (element.TryGetProperty(propertyName, out property))
        {
            return true;
        }

        foreach (var child in element.EnumerateObject())
        {
            if (TryFindJsonProperty(child.Value, propertyName, out property))
            {
                return true;
            }
        }
    }
    else if (element.ValueKind == JsonValueKind.Array)
    {
        foreach (var child in element.EnumerateArray())
        {
            if (TryFindJsonProperty(child, propertyName, out property))
            {
                return true;
            }
        }
    }

    property = default;
    return false;
}

static string BuildChatCompletionsEndpoint(RuntimeModelSettings settings)
{
    var normalized = settings.BaseUrl.Trim().TrimEnd('/');
    if (normalized.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
    {
        return normalized;
    }

    if (normalized.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ||
        normalized.EndsWith("/v1beta/openai", StringComparison.OrdinalIgnoreCase))
    {
        return $"{normalized}/chat/completions";
    }

    return settings.Provider switch
    {
        "deepseek" or "gemini" => $"{normalized}/chat/completions",
        _ => $"{normalized}/v1/chat/completions"
    };
}

static string? FindRhinoMcpRouter()
{
    var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    var packageRoot = Path.Combine(appData, "McNeel", "Rhinoceros", "packages", "8.0", "Rhino-MCP-Platform");
    if (!Directory.Exists(packageRoot))
    {
        return null;
    }

    return Directory
        .EnumerateDirectories(packageRoot)
        .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
        .Select(path => Path.Combine(path, "router", "win-x64", "rhino-mcp-router.exe"))
        .FirstOrDefault(File.Exists);
}

static async Task<McpClient> CreateRhinoMcpClientAsync(
    string routerPath,
    RouterEnvironment routerEnvironment,
    CancellationToken cancellationToken)
{
    var transportOptions = new StdioClientTransportOptions
    {
        Name = "rhino",
        Command = routerPath,
        Arguments = ["--default-version", "8"],
        WorkingDirectory = Path.GetDirectoryName(routerPath),
        EnvironmentVariables = routerEnvironment.EnvironmentVariables
    };

    var clientOptions = new McpClientOptions
    {
        ProtocolVersion = "2024-11-05",
        ClientInfo = new Implementation
        {
            Name = "rhino-ai-agent-runtime",
            Version = "0.2.0"
        }
    };

    var transport = new StdioClientTransport(transportOptions, loggerFactory: null);
    return await McpClient.CreateAsync(
        transport,
        clientOptions,
        loggerFactory: null,
        cancellationToken);
}

static async Task<string> CallRhinoMcpToolAsync(
    McpClient client,
    string toolName,
    IReadOnlyDictionary<string, object?> arguments,
    CancellationToken cancellationToken)
{
    var result = await client.CallToolAsync(
        toolName,
        arguments,
        progress: null,
        options: null,
        cancellationToken);

    return JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
}

static RouterEnvironment CreateRouterEnvironment()
{
    if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RHINO_MCP_HOME")))
    {
        return new RouterEnvironment(null, null);
    }

    var defaultBaseDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "McNeel",
        "rhino-mcp");

    if (CanUseRouterStateDirectory(defaultBaseDir))
    {
        return new RouterEnvironment(null, null);
    }

    var fallbackRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RhinoAiAgent",
        "rhino-mcp-home");
    Directory.CreateDirectory(fallbackRoot);

    return new RouterEnvironment(
        fallbackRoot,
        new Dictionary<string, string?> { ["RHINO_MCP_HOME"] = fallbackRoot });
}

static bool CanUseRouterStateDirectory(string baseDir)
{
    try
    {
        Directory.CreateDirectory(baseDir);

        var probePath = Path.Combine(baseDir, $".write-test-{Guid.NewGuid():N}");
        File.WriteAllText(probePath, "ok");
        File.Delete(probePath);

        foreach (var fileName in new[] { "state.db", "state.db-wal", "state.db-shm" })
        {
            var path = Path.Combine(baseDir, fileName);
            if (!File.Exists(path))
            {
                continue;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        }

        return true;
    }
    catch
    {
        return false;
    }
}

void UpdateToolDiagnostics(string routerPath, IReadOnlyList<McpToolDescriptor> tools)
{
    lock (diagnosticsLock)
    {
        lastRouterPath = routerPath;
        lastTools = tools.ToList();
    }
}

void UpdateSlotStatus(string status)
{
    lock (diagnosticsLock)
    {
        lastSlotStatus = status;
    }
}

void AddRecentToolCall(ToolCallLog log)
{
    lock (diagnosticsLock)
    {
        recentToolCalls.Add(log);
        if (recentToolCalls.Count > 40)
        {
            recentToolCalls.RemoveRange(0, recentToolCalls.Count - 40);
        }
    }
}

static RuntimeModelSettings LoadInitialModelSettings()
{
    var saved = LoadSavedModelSettings();
    var provider = NormalizeProvider(saved.Provider, DefaultProvider);
    var baseUrl = NormalizeBaseUrl(saved.BaseUrl, provider, GetDefaultBaseUrl(provider));
    var model = NormalizeModel(saved.Model, provider, GetDefaultModel(provider));
    var rememberApiKey = saved.RememberApiKey;
    var apiKey = rememberApiKey ? ReadSavedApiKey() : "";

    return new RuntimeModelSettings(provider, baseUrl, model, apiKey, rememberApiKey);
}

static ModelSettingsResponse CreateModelSettingsResponse(RuntimeModelSettings settings, bool hasSavedApiKey) =>
    new(
        Provider: settings.Provider,
        BaseUrl: settings.BaseUrl,
        Model: settings.Model,
        ApiKeyPreview: MaskSecret(settings.ApiKey),
        RememberApiKey: settings.RememberApiKey,
        HasSavedApiKey: hasSavedApiKey);

static SavedModelSettings LoadSavedModelSettings()
{
    try
    {
        var path = GetSettingsPath();
        if (!File.Exists(path))
        {
            return new SavedModelSettings(null, null, null, false);
        }

        var saved = JsonSerializer.Deserialize<SavedModelSettings>(File.ReadAllText(path), CreateJsonOptions());
        return saved ?? new SavedModelSettings(null, null, null, false);
    }
    catch
    {
        return new SavedModelSettings(null, null, null, false);
    }
}

static void SaveModelSettings(RuntimeModelSettings settings)
{
    try
    {
        var path = GetSettingsPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? AppContext.BaseDirectory);
        var saved = new SavedModelSettings(settings.Provider, settings.BaseUrl, settings.Model, settings.RememberApiKey);
        var json = JsonSerializer.Serialize(saved, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
        File.WriteAllText(path, json, Encoding.UTF8);
    }
    catch
    {
        // Settings persistence must not break model usage.
    }
}

static string GetSettingsPath()
{
    var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    var root = string.IsNullOrWhiteSpace(appData)
        ? AppContext.BaseDirectory
        : Path.Combine(appData, "RhinoAiAgent");

    return Path.Combine(root, "settings.json");
}

static string GetDefaultBaseUrl(string provider) =>
    provider switch
    {
        "gemini" => GeminiOpenAiBaseUrl,
        "deepseek" => DefaultModelBaseUrl,
        _ => DefaultModelBaseUrl
    };

static string GetDefaultModel(string provider) =>
    provider switch
    {
        "gemini" => GeminiDefaultModel,
        "deepseek" => DefaultModel,
        _ => DefaultModel
    };

static string ReadSavedApiKey() => CredentialStore.Read(CredentialTargetName) ?? "";

static bool HasSavedApiKey() => !string.IsNullOrWhiteSpace(ReadSavedApiKey());

static void WriteSavedApiKey(string apiKey)
{
    try
    {
        CredentialStore.Write(CredentialTargetName, apiKey);
    }
    catch
    {
        // Credential storage failures are surfaced by hasSavedApiKey=false.
    }
}

static void DeleteSavedApiKey()
{
    try
    {
        CredentialStore.Delete(CredentialTargetName);
    }
    catch
    {
        // Missing or unavailable credential stores are non-fatal.
    }
}

static string MaskSecret(string? value)
{
    if (string.IsNullOrWhiteSpace(value))
    {
        return "";
    }

    var trimmed = value.Trim();
    return trimmed.Length <= 8 ? "****" : $"{trimmed[..4]}...{trimmed[^4..]}";
}

static string NormalizeApiKey(string? value)
{
    if (string.IsNullOrWhiteSpace(value))
    {
        return "";
    }

    var cleaned = value
        .Replace("\u200b", "")
        .Replace("\u200c", "")
        .Replace("\u200d", "")
        .Replace("\ufeff", "")
        .Replace("\u00a0", " ")
        .Replace("\u3000", " ")
        .Trim();

    if (cleaned.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
    {
        cleaned = cleaned["Authorization:".Length..].Trim();
    }

    if (cleaned.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
    {
        cleaned = cleaned["Bearer ".Length..].Trim();
    }

    cleaned = cleaned.Trim('"', '\'');
    return Regex.Replace(cleaned, @"\s+", "");
}

static string? ValidateApiKeyForHeader(string apiKey)
{
    if (string.IsNullOrWhiteSpace(apiKey))
    {
        return "Please enter an API key first.";
    }

    if (apiKey.Any(ch => ch > 0x7f || char.IsControl(ch)))
    {
        return "API key contains non-ASCII or invisible characters. Paste only the raw key, for example sk-..., without Chinese text, full-width spaces, or comments.";
    }

    return null;
}

internal sealed record HealthResponse(
    string Status,
    string Service,
    string Version,
    string BuildMarker,
    bool CanExecute,
    string ExecutionMode,
    bool SupportsCancel,
    bool IsExecuting,
    string RouterPath,
    string SlotStatus,
    int ToolCount,
    string[] AvailableTools,
    ToolCallLog[] RecentToolCalls,
    DateTimeOffset TimeUtc);

internal sealed record ToolsResponse(
    bool Ok,
    string Message,
    string RouterPath,
    IReadOnlyList<McpToolDescriptor> Tools);

internal sealed record ModelSettingsRequest(
    string? Provider,
    string? BaseUrl,
    string? Model,
    string? ApiKey,
    bool? RememberApiKey,
    bool? ClearSavedApiKey);

internal sealed record RuntimeModelSettings(
    string Provider,
    string BaseUrl,
    string Model,
    string ApiKey,
    bool RememberApiKey);

internal sealed record ModelSettingsResponse(
    string Provider,
    string BaseUrl,
    string Model,
    string ApiKeyPreview,
    bool RememberApiKey,
    bool HasSavedApiKey);

internal sealed record SavedModelSettings(
    string? Provider,
    string? BaseUrl,
    string? Model,
    bool RememberApiKey);

internal sealed record TestResponse(
    bool Ok,
    string Message);

internal sealed record ChatRequest(
    [property: JsonPropertyName("message")] string Message,
    string? Provider,
    string? BaseUrl,
    string? Model,
    string? ApiKey);

internal sealed record ChatResponse(
    string Reply,
    bool RequiresConfirmation);

internal sealed record ExecuteResponse(
    bool Ok,
    string Reply,
    bool Executed,
    IReadOnlyList<ToolCallLog>? ToolCalls = null,
    bool SafetyBlocked = false,
    string? FriendlyReply = null,
    string? RawReply = null);

internal sealed record PlanBuildResult(
    bool Ok,
    string Message,
    ExecutionPlan? Plan,
    string PlanJson);

internal sealed record ExecutionPlan(
    string Summary,
    bool RequiresConfirmation,
    List<ExecutionOperation> Operations,
    string SafetyNote);

internal sealed record ExecutionOperation
{
    public string? Tool { get; init; }

    public string? Note { get; init; }

    public Dictionary<string, object?>? Arguments { get; init; }

    public string? Type { get; init; }

}

internal sealed record McpToolDescriptor(
    string Name,
    string Description,
    string InputSchemaJson);

internal sealed record ModelToolCall(
    string Id,
    string Name,
    Dictionary<string, object?> Arguments);

internal sealed record ToolCallLog(
    string Tool,
    string ArgumentsSummary,
    string Status,
    string ResultSummary,
    DateTimeOffset Time);

internal sealed record ToolExecutionResult(
    bool Ok,
    string ModelContent,
    ToolCallLog Log,
    bool SafetyBlocked);

internal sealed record ToolChatResult(
    bool Ok,
    string Message,
    IReadOnlyList<ModelToolCall> ToolCalls,
    JsonElement? RawToolCalls)
{
    public static ToolChatResult Success(string message, IReadOnlyList<ModelToolCall> toolCalls, JsonElement? rawToolCalls) =>
        new(true, message, toolCalls, rawToolCalls);

    public static ToolChatResult Fail(string message) => new(false, message, [], null);
}

internal sealed record AgentExecutionResult(
    bool Ok,
    string Message,
    IReadOnlyList<ToolCallLog> ToolCalls,
    bool SafetyBlocked,
    bool CanFallback)
{
    public static AgentExecutionResult Success(string message, IReadOnlyList<ToolCallLog> toolCalls, bool safetyBlocked) =>
        new(true, message, toolCalls, safetyBlocked, false);

    public static AgentExecutionResult Fail(string message, bool canFallback) =>
        new(false, message, [], false, canFallback);

    public static AgentExecutionResult Fail(string message, IReadOnlyList<ToolCallLog> toolCalls, bool safetyBlocked, bool canFallback) =>
        new(false, message, toolCalls, safetyBlocked, canFallback);
}

internal sealed record PlanExecutionResult(
    bool Ok,
    string Message,
    bool Executed,
    IReadOnlyList<ToolCallLog> ToolCalls,
    bool SafetyBlocked)
{
    public static PlanExecutionResult Fail(string message, IReadOnlyList<ToolCallLog> toolCalls, bool safetyBlocked) =>
        new(false, message, toolCalls.Count > 0, toolCalls, safetyBlocked);
}

internal sealed record OperationExecutionResult(
    bool Ok,
    string Message)
{
    public static OperationExecutionResult Success(string message) => new(true, message);

    public static OperationExecutionResult Fail(string message) => new(false, message);
}

internal sealed record RhinoToolResult(
    bool Ok,
    string PayloadJson,
    string? AutoSpawnedSlotId,
    string ErrorMessage)
{
    public static RhinoToolResult Success(string payloadJson, string? autoSpawnedSlotId) =>
        new(true, payloadJson, autoSpawnedSlotId, "");

    public static RhinoToolResult Fail(string errorMessage, string payloadJson, string? autoSpawnedSlotId) =>
        new(false, payloadJson, autoSpawnedSlotId, errorMessage);
}

internal sealed record ModelCallResult(
    bool Ok,
    string Message)
{
    public static ModelCallResult Success(string message) => new(true, message);

    public static ModelCallResult Fail(string message) => new(false, message);
}

internal sealed record RouterEnvironment(
    string? HomeOverride,
    IDictionary<string, string?>? EnvironmentVariables);

internal static class CredentialStore
{
    private const int CredentialTypeGeneric = 1;
    private const int CredentialPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    public static string? Read(string targetName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        if (!CredRead(targetName, CredentialTypeGeneric, 0, out var credentialPtr))
        {
            return null;
        }

        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(credentialPtr);
            if (credential.CredentialBlobSize <= 0 || credential.CredentialBlob == IntPtr.Zero)
            {
                return "";
            }

            var bytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
            return Encoding.Unicode.GetString(bytes).TrimEnd('\0');
        }
        finally
        {
            CredFree(credentialPtr);
        }
    }

    public static void Write(string targetName, string secret)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(secret))
        {
            return;
        }

        var targetNamePtr = IntPtr.Zero;
        var blobPtr = IntPtr.Zero;
        var userNamePtr = IntPtr.Zero;

        try
        {
            var bytes = Encoding.Unicode.GetBytes(secret);
            targetNamePtr = Marshal.StringToCoTaskMemUni(targetName);
            blobPtr = Marshal.AllocCoTaskMem(bytes.Length);
            Marshal.Copy(bytes, 0, blobPtr, bytes.Length);
            userNamePtr = Marshal.StringToCoTaskMemUni("RhinoAiAgent");

            var credential = new NativeCredential
            {
                Type = CredentialTypeGeneric,
                TargetName = targetNamePtr,
                CredentialBlobSize = bytes.Length,
                CredentialBlob = blobPtr,
                Persist = CredentialPersistLocalMachine,
                UserName = userNamePtr
            };

            if (!CredWrite(ref credential, 0))
            {
                throw new InvalidOperationException($"Credential write failed with Windows error {Marshal.GetLastWin32Error()}.");
            }
        }
        finally
        {
            if (targetNamePtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(targetNamePtr);
            }

            if (blobPtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(blobPtr);
            }

            if (userNamePtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(userNamePtr);
            }
        }
    }

    public static void Delete(string targetName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        if (!CredDelete(targetName, CredentialTypeGeneric, 0))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != ErrorNotFound)
            {
                throw new InvalidOperationException($"Credential delete failed with Windows error {error}.");
            }
        }
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int reservedFlag, out IntPtr credentialPtr);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref NativeCredential credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll", SetLastError = false)]
    private static extern void CredFree(IntPtr buffer);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public int Flags;
        public int Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public long LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }
}
