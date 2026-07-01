using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

const string DefaultModelBaseUrl = "https://api.deepseek.com";
const string DefaultModel = "deepseek-v4-pro";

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

var modelSettings = new RuntimeModelSettings(
    Provider: "deepseek",
    BaseUrl: DefaultModelBaseUrl,
    Model: DefaultModel,
    ApiKey: "");

app.MapGet("/health", () => Results.Json(new HealthResponse(
    Status: "ok",
    Service: "RhinoAiAgent.Runtime",
    Version: typeof(Program).Assembly.GetName().Version?.ToString() ?? "dev",
    TimeUtc: DateTimeOffset.UtcNow)));

app.MapPost("/settings/model", (ModelSettingsRequest request) =>
{
    modelSettings = modelSettings with
    {
        Provider = string.IsNullOrWhiteSpace(request.Provider) ? "deepseek" : request.Provider.Trim(),
        BaseUrl = string.IsNullOrWhiteSpace(request.BaseUrl) ? DefaultModelBaseUrl : request.BaseUrl.Trim().TrimEnd('/'),
        Model = string.IsNullOrWhiteSpace(request.Model) ? DefaultModel : request.Model.Trim(),
        ApiKey = string.IsNullOrWhiteSpace(request.ApiKey) ? modelSettings.ApiKey : request.ApiKey.Trim()
    };

    return Results.Json(new ModelSettingsResponse(
        Provider: modelSettings.Provider,
        BaseUrl: modelSettings.BaseUrl,
        Model: modelSettings.Model,
        ApiKeyPreview: MaskSecret(modelSettings.ApiKey)));
});

app.MapPost("/test/model", async (ModelSettingsRequest request, IHttpClientFactory httpClientFactory) =>
{
    var settings = MergeSettings(modelSettings, request);

    if (string.IsNullOrWhiteSpace(settings.ApiKey))
    {
        return Results.Json(new TestResponse(false, "请先填写 DeepSeek API key。"));
    }

    var result = await TestModelAsync(httpClientFactory.CreateClient(), settings, CancellationToken.None);
    return Results.Json(result);
});

app.MapPost("/test/rhino", async () =>
{
    var routerPath = FindRhinoMcpRouter();
    if (routerPath is null)
    {
        return Results.Json(new TestResponse(false, "找不到 Rhino MCP router。请确认 Rhino-MCP-Platform 已经通过 Yak 安装。"));
    }

    try
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var routerEnvironment = CreateRouterEnvironment();
        var readiness = await EnsureRhinoReadyAsync(routerPath, routerEnvironment, cts.Token);
        return Results.Json(new TestResponse(readiness.Ok, readiness.Message));
    }
    catch (Exception ex)
    {
        return Results.Json(new TestResponse(false, $"Rhino MCP 测试失败：{ex.Message}"));
    }
});

app.MapPost("/chat", async (ChatRequest request, IHttpClientFactory httpClientFactory) =>
{
    if (string.IsNullOrWhiteSpace(request.Message))
    {
        return Results.Json(new ChatResponse("请输入任务。", false));
    }

    var settings = MergeChatSettings(modelSettings, request);

    if (string.IsNullOrWhiteSpace(settings.ApiKey))
    {
        return Results.Json(new ChatResponse("请先填写 DeepSeek API key，然后再发送任务。", false));
    }

    var result = await SendChatAsync(httpClientFactory.CreateClient(), settings, request.Message, maxTokens: 512, CancellationToken.None);
    return Results.Json(new ChatResponse(result.Message, false));
});

app.MapPost("/execute", async (ChatRequest request, IHttpClientFactory httpClientFactory) =>
{
    if (string.IsNullOrWhiteSpace(request.Message))
    {
        return Results.Json(new ExecuteResponse(false, "请输入要在 Rhino 中执行的任务。", false));
    }

    var routerPath = FindRhinoMcpRouter();
    if (routerPath is null)
    {
        return Results.Json(new ExecuteResponse(false, "找不到 Rhino MCP router。请确认 Rhino-MCP-Platform 已经通过 Yak 安装。", false));
    }

    var settings = MergeChatSettings(modelSettings, request);
    var planResult = await BuildExecutionPlanAsync(
        httpClientFactory.CreateClient(),
        settings,
        request.Message,
        CancellationToken.None);

    if (!planResult.Ok || planResult.Plan is null)
    {
        return Results.Json(new ExecuteResponse(false, planResult.Message, false));
    }

    if (planResult.Plan.Operations.Count == 0)
    {
        return Results.Json(new ExecuteResponse(
            false,
            $"我还没有可执行的 Rhino 操作。\n\n当前执行器只支持 `create_box`。你可以先试：创建一个 10m x 6m x 3m 的盒子，命名为 TestBox。\n\n计划：\n```json\n{PrettyJson(planResult.PlanJson)}\n```",
            false));
    }

    try
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
        var routerEnvironment = CreateRouterEnvironment();
        var readiness = await EnsureRhinoReadyAsync(routerPath, routerEnvironment, cts.Token);
        if (!readiness.Ok)
        {
            return Results.Json(new ExecuteResponse(false, readiness.Message, false));
        }

        var executed = new List<string>();
        foreach (var operation in planResult.Plan.Operations.Take(3))
        {
            var execution = await ExecuteOperationAsync(routerPath, routerEnvironment, operation, cts.Token);
            if (!execution.Ok)
            {
                return Results.Json(new ExecuteResponse(false, execution.Message, executed.Count > 0));
            }

            executed.Add(execution.Message);
        }

        var reply = string.Join(
            Environment.NewLine + Environment.NewLine,
            new[]
            {
                $"已执行：{planResult.Plan.Summary}",
                readiness.Message,
                string.Join(Environment.NewLine + Environment.NewLine, executed),
                $"执行计划：\n```json\n{PrettyJson(planResult.PlanJson)}\n```"
            });

        return Results.Json(new ExecuteResponse(true, reply, true));
    }
    catch (Exception ex)
    {
        return Results.Json(new ExecuteResponse(false, $"执行 Rhino 操作失败：{ex.Message}", false));
    }
});

app.MapPost("/plan", async (ChatRequest request, IHttpClientFactory httpClientFactory) =>
{
    if (string.IsNullOrWhiteSpace(request.Message))
    {
        return Results.Json(new ChatResponse("请输入任务。", false));
    }

    var settings = MergeChatSettings(modelSettings, request);

    if (string.IsNullOrWhiteSpace(settings.ApiKey))
    {
        return Results.Json(new ChatResponse("请先填写 DeepSeek API key，然后再生成操作计划。", false));
    }

    var prompt = string.Join(Environment.NewLine,
        "请把用户的 Rhino 建模任务转成一个安全、简短的操作计划。",
        "只输出 JSON，不要 Markdown，不要解释。",
        "JSON 格式：",
        "{",
        "  \"summary\": \"一句话说明要做什么\",",
        "  \"requiresConfirmation\": true,",
        "  \"operations\": [",
        "    {",
        "      \"type\": \"create_box\",",
        "      \"name\": \"TestBox\",",
        "      \"dimensions\": {\"x\": 10, \"y\": 6, \"z\": 3},",
        "      \"layer\": \"AI_Test\"",
        "    }",
        "  ],",
        "  \"safetyNote\": \"不会删除现有对象\"",
        "}",
        "如果用户任务不是建模任务，也按上面 JSON 给出 summary，并让 operations 为空数组。",
        "",
        $"用户任务：{request.Message}");

    var result = await SendChatAsync(httpClientFactory.CreateClient(), settings, prompt, maxTokens: 512, CancellationToken.None);
    return Results.Json(new ChatResponse(result.Message, result.Ok));
});

app.Run();

static RuntimeModelSettings MergeSettings(RuntimeModelSettings current, ModelSettingsRequest request)
{
    return current with
    {
        Provider = string.IsNullOrWhiteSpace(request.Provider) ? current.Provider : request.Provider.Trim(),
        BaseUrl = string.IsNullOrWhiteSpace(request.BaseUrl) ? current.BaseUrl : request.BaseUrl.Trim().TrimEnd('/'),
        Model = string.IsNullOrWhiteSpace(request.Model) ? current.Model : request.Model.Trim(),
        ApiKey = string.IsNullOrWhiteSpace(request.ApiKey) ? current.ApiKey : request.ApiKey.Trim()
    };
}

static RuntimeModelSettings MergeChatSettings(RuntimeModelSettings current, ChatRequest request)
{
    return current with
    {
        Provider = string.IsNullOrWhiteSpace(request.Provider) ? current.Provider : request.Provider.Trim(),
        BaseUrl = string.IsNullOrWhiteSpace(request.BaseUrl) ? current.BaseUrl : request.BaseUrl.Trim().TrimEnd('/'),
        Model = string.IsNullOrWhiteSpace(request.Model) ? current.Model : request.Model.Trim(),
        ApiKey = string.IsNullOrWhiteSpace(request.ApiKey) ? current.ApiKey : request.ApiKey.Trim()
    };
}

static async Task<TestResponse> TestModelAsync(HttpClient httpClient, RuntimeModelSettings settings, CancellationToken cancellationToken)
{
    try
    {
        var result = await SendChatAsync(httpClient, settings, "请只回复 ok，用来测试模型连接。", maxTokens: 32, cancellationToken);
        if (!result.Ok)
        {
            return new TestResponse(false, result.Message);
        }

        return string.IsNullOrWhiteSpace(result.Message)
            ? new TestResponse(false, "模型返回为空，请检查模型名。")
            : new TestResponse(true, $"模型连接成功：{result.Message}");
    }
    catch (HttpRequestException ex)
    {
        return new TestResponse(false, $"网络或接口连接失败：{ex.Message}");
    }
    catch (TaskCanceledException)
    {
        return new TestResponse(false, "模型请求超时，请检查网络、base URL 或模型服务状态。");
    }
    catch (Exception ex)
    {
        return new TestResponse(false, $"模型测试失败：{ex.Message}");
    }
}

static async Task<PlanBuildResult> BuildExecutionPlanAsync(
    HttpClient httpClient,
    RuntimeModelSettings settings,
    string userTask,
    CancellationToken cancellationToken)
{
    var localPlan = TryBuildLocalExecutionPlan(userTask);
    if (localPlan is not null)
    {
        var localJson = JsonSerializer.Serialize(localPlan, JsonOptions);
        return new PlanBuildResult(true, "已识别为本地可执行建模任务。", localPlan, localJson);
    }

    if (string.IsNullOrWhiteSpace(settings.ApiKey))
    {
        return new PlanBuildResult(false, "请先填写 DeepSeek API key，或先试一个明确盒子任务：创建一个 10m x 6m x 3m 的盒子，命名为 TestBox。", null, "");
    }

    var prompt = string.Join(Environment.NewLine,
        "把用户的 Rhino 建模任务转成安全的 JSON 操作计划。",
        "只输出 JSON，不要 Markdown，不要解释。",
        "当前只允许一种可执行操作：create_box。",
        "如果无法映射为 create_box，让 operations 为空数组。",
        "JSON 格式：",
        "{",
        "  \"summary\": \"一句话说明要做什么\",",
        "  \"requiresConfirmation\": false,",
        "  \"operations\": [",
        "    {",
        "      \"type\": \"create_box\",",
        "      \"name\": \"TestBox\",",
        "      \"dimensions\": {\"x\": 10, \"y\": 6, \"z\": 3},",
        "      \"layer\": \"AI_Test\"",
        "    }",
        "  ],",
        "  \"safetyNote\": \"不会删除现有对象\"",
        "}",
        "",
        $"用户任务：{userTask}");

    var result = await SendChatAsync(httpClient, settings, prompt, maxTokens: 512, cancellationToken);
    if (!result.Ok)
    {
        return new PlanBuildResult(false, result.Message, null, "");
    }

    var json = ExtractJsonObject(result.Message);
    var plan = ParseExecutionPlan(json);
    if (plan is null)
    {
        return new PlanBuildResult(false, $"模型没有返回可解析的执行计划：\n\n{result.Message}", null, json);
    }

    return new PlanBuildResult(true, "已生成执行计划。", plan, json);
}

static ExecutionPlan? TryBuildLocalExecutionPlan(string userTask)
{
    var dimensionMatch = Regex.Match(
        userTask,
        @"(?<x>\d+(?:\.\d+)?)\s*m?\s*[xX×*]\s*(?<y>\d+(?:\.\d+)?)\s*m?\s*[xX×*]\s*(?<z>\d+(?:\.\d+)?)\s*m?",
        RegexOptions.IgnoreCase);

    if (!dimensionMatch.Success || !ContainsBoxIntent(userTask))
    {
        return null;
    }

    var name = ExtractObjectName(userTask);
    var dimensions = new BoxDimensions(
        ParseInvariantDouble(dimensionMatch.Groups["x"].Value),
        ParseInvariantDouble(dimensionMatch.Groups["y"].Value),
        ParseInvariantDouble(dimensionMatch.Groups["z"].Value));

    return new ExecutionPlan(
        $"创建盒子 {name}，尺寸 {dimensions.X:g}m x {dimensions.Y:g}m x {dimensions.Z:g}m。",
        RequiresConfirmation: false,
        Operations:
        [
            new ExecutionOperation("create_box", name, dimensions, "AI_Test")
        ],
        SafetyNote: "只新增对象，不删除现有对象。");
}

static bool ContainsBoxIntent(string text)
{
    return text.Contains("box", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("盒", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("箱", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("长方体", StringComparison.OrdinalIgnoreCase);
}

static string ExtractObjectName(string text)
{
    foreach (var pattern in new[]
    {
        @"命名为\s*(?<name>[\w\-\u4e00-\u9fff]+)",
        @"名字(?:叫|为)\s*(?<name>[\w\-\u4e00-\u9fff]+)",
        @"named\s+(?<name>[\w\-]+)",
        @"name\s+(?<name>[\w\-]+)"
    })
    {
        var match = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
        if (match.Success)
        {
            return SanitizeRhinoName(match.Groups["name"].Value);
        }
    }

    return "AI_Box";
}

static string SanitizeRhinoName(string value)
{
    var trimmed = value.Trim();
    return string.IsNullOrWhiteSpace(trimmed)
        ? "AI_Box"
        : Regex.Replace(trimmed, @"[^\w\-\u4e00-\u9fff]", "_");
}

static double ParseInvariantDouble(string value) =>
    double.Parse(value, CultureInfo.InvariantCulture);

static ExecutionPlan? ParseExecutionPlan(string json)
{
    try
    {
        var plan = JsonSerializer.Deserialize<ExecutionPlan>(json, JsonOptions);
        if (plan is null)
        {
            return null;
        }

        var operations = plan.Operations
            .Where(op => string.Equals(op.Type, "create_box", StringComparison.OrdinalIgnoreCase) && op.Dimensions is not null)
            .Select(op => op with
            {
                Type = "create_box",
                Name = SanitizeRhinoName(string.IsNullOrWhiteSpace(op.Name) ? "AI_Box" : op.Name),
                Layer = string.IsNullOrWhiteSpace(op.Layer) ? "AI_Test" : op.Layer
            })
            .ToList();

        return plan with
        {
            Summary = string.IsNullOrWhiteSpace(plan.Summary) ? "执行 Rhino 建模操作。" : plan.Summary,
            Operations = operations,
            SafetyNote = string.IsNullOrWhiteSpace(plan.SafetyNote) ? "只执行白名单操作。" : plan.SafetyNote
        };
    }
    catch
    {
        return null;
    }
}

static async Task<OperationExecutionResult> EnsureRhinoReadyAsync(
    string routerPath,
    RouterEnvironment routerEnvironment,
    CancellationToken cancellationToken)
{
    var raw = await CallRhinoMcpToolAsync(
        routerPath,
        routerEnvironment,
        "list_objects",
        new Dictionary<string, object?> { ["limit"] = 5 },
        cancellationToken);

    var parsed = ParseRhinoToolResult(raw);
    if (!parsed.Ok)
    {
        return OperationExecutionResult.Fail($"Rhino MCP 可达，但还不能操作 Rhino：{parsed.ErrorMessage}");
    }

    var autoSlot = parsed.AutoSpawnedSlotId is null ? "" : $" 自动接入 Rhino slot：{parsed.AutoSpawnedSlotId}。";
    return OperationExecutionResult.Success($"Rhino MCP 已可操作。{autoSlot}list_objects 返回：\n```json\n{PrettyJson(parsed.PayloadJson)}\n```");
}

static async Task<OperationExecutionResult> ExecuteOperationAsync(
    string routerPath,
    RouterEnvironment routerEnvironment,
    ExecutionOperation operation,
    CancellationToken cancellationToken)
{
    if (!string.Equals(operation.Type, "create_box", StringComparison.OrdinalIgnoreCase))
    {
        return OperationExecutionResult.Fail($"暂不支持操作类型：{operation.Type}");
    }

    if (operation.Dimensions is not { } dimensions)
    {
        return OperationExecutionResult.Fail("create_box 缺少 dimensions。");
    }

    var script = BuildCreateBoxPython(operation.Name, operation.Layer ?? "AI_Test", dimensions);
    var raw = await CallRhinoMcpToolAsync(
        routerPath,
        routerEnvironment,
        "run_python",
        new Dictionary<string, object?> { ["script"] = script },
        cancellationToken);

    var parsed = ParseRhinoToolResult(raw);
    if (!parsed.Ok)
    {
        return OperationExecutionResult.Fail($"run_python 执行失败：{parsed.ErrorMessage}");
    }

    var stdout = ExtractJsonStringProperty(parsed.PayloadJson, "stdout");
    var error = ExtractJsonStringProperty(parsed.PayloadJson, "error");
    if (!string.IsNullOrWhiteSpace(error))
    {
        return OperationExecutionResult.Fail($"Rhino Python 报错：\n```text\n{error}\n```");
    }

    var verifyRaw = await CallRhinoMcpToolAsync(
        routerPath,
        routerEnvironment,
        "list_objects",
        new Dictionary<string, object?> { ["names"] = new[] { operation.Name }, ["limit"] = 10 },
        cancellationToken);
    var verify = ParseRhinoToolResult(verifyRaw);

    var message = string.Join(
        Environment.NewLine,
        $"已在 Rhino 中创建对象 `{operation.Name}`。",
        $"尺寸：{dimensions.X:g}m x {dimensions.Y:g}m x {dimensions.Z:g}m。",
        $"图层：{operation.Layer ?? "AI_Test"}。",
        "",
        "执行脚本：",
        $"```python\n{script}\n```",
        "",
        "Rhino 返回：",
        $"```json\n{PrettyJson(stdout)}\n```",
        "",
        verify.Ok
            ? $"验证结果：\n```json\n{PrettyJson(verify.PayloadJson)}\n```"
            : $"验证失败：{verify.ErrorMessage}");

    return OperationExecutionResult.Success(message);
}

static string BuildCreateBoxPython(string name, string layer, BoxDimensions dimensions)
{
    static string D(double value) => value.ToString("G17", CultureInfo.InvariantCulture);

    return string.Join("\n",
        "import json",
        "import System.Drawing",
        "import Rhino",
        "from Rhino.Geometry import Box, Interval, Plane",
        "",
        "doc = __rhino_doc__",
        $"name = {JsonSerializer.Serialize(name)}",
        $"layer_name = {JsonSerializer.Serialize(layer)}",
        $"x = {D(dimensions.X)}",
        $"y = {D(dimensions.Y)}",
        $"z = {D(dimensions.Z)}",
        "",
        "layer_index = doc.Layers.FindByFullPath(layer_name, -1)",
        "if layer_index < 0:",
        "    layer_index = doc.Layers.Add(layer_name, System.Drawing.Color.FromArgb(47, 113, 204))",
        "",
        "box = Box(Plane.WorldXY, Interval(0, x), Interval(0, y), Interval(0, z))",
        "attrs = Rhino.DocObjects.ObjectAttributes()",
        "attrs.Name = name",
        "attrs.LayerIndex = layer_index",
        "object_id = doc.Objects.AddBrep(box.ToBrep(), attrs)",
        "doc.Views.Redraw()",
        "",
        "print(json.dumps({",
        "    'created': True,",
        "    'id': str(object_id),",
        "    'name': name,",
        "    'layer': layer_name,",
        "    'dimensions': {'x': x, 'y': y, 'z': z}",
        "}, ensure_ascii=False))");
}

static RhinoToolResult ParseRhinoToolResult(string raw)
{
    try
    {
        var text = ExtractFirstTextBlock(raw) ?? raw;
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;

        if (root.TryGetProperty("error", out var errorElement) && errorElement.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
        {
            var code = ReadStringProperty(errorElement, "code");
            var message = ReadStringProperty(errorElement, "message");
            return RhinoToolResult.Fail(string.IsNullOrWhiteSpace(code) ? message : $"{code}: {message}", "", null);
        }

        var payloadJson = root.TryGetProperty("payload", out var payload)
            ? payload.GetRawText()
            : "{}";

        string? autoSlotId = null;
        if (root.TryGetProperty("autoSpawnedSlot", out var slot) && slot.ValueKind == JsonValueKind.Object)
        {
            autoSlotId = ReadStringProperty(slot, "slotId");
        }

        return RhinoToolResult.Success(payloadJson, autoSlotId);
    }
    catch (Exception ex)
    {
        return RhinoToolResult.Fail($"无法解析 Rhino MCP 返回：{ex.Message}", raw, null);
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

static string ReadStringProperty(JsonElement element, string propertyName)
{
    return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
        ? value.GetString() ?? ""
        : "";
}

static async Task<ModelCallResult> SendChatAsync(
    HttpClient httpClient,
    RuntimeModelSettings settings,
    string message,
    int maxTokens,
    CancellationToken cancellationToken)
{
    try
    {
        httpClient.Timeout = TimeSpan.FromSeconds(60);

        var endpointText = $"{settings.BaseUrl.TrimEnd('/')}/chat/completions";
        if (!Uri.TryCreate(endpointText, UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != Uri.UriSchemeHttps && endpoint.Scheme != Uri.UriSchemeHttp))
        {
            return ModelCallResult.Fail($"Base URL 不合法：{settings.BaseUrl}");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);

        var payload = new Dictionary<string, object?>
        {
            ["model"] = settings.Model,
            ["messages"] = new[]
            {
                new { role = "system", content = "你是 Rhino AI Agent 的内部演示助手。回复要简短、清晰、可执行。" },
                new { role = "user", content = message }
            },
            ["stream"] = false,
            ["max_tokens"] = maxTokens
        };

        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var response = await httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return ModelCallResult.Fail(FormatModelError(response.StatusCode, body));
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

        return ModelCallResult.Fail($"模型返回格式不符合预期：{SummarizeBody(body)}");
    }
    catch (HttpRequestException ex)
    {
        return ModelCallResult.Fail($"网络或接口连接失败：{ex.Message}");
    }
    catch (TaskCanceledException)
    {
        return ModelCallResult.Fail("模型请求超时，请检查网络、base URL 或模型服务状态。");
    }
    catch (JsonException ex)
    {
        return ModelCallResult.Fail($"模型返回不是有效 JSON：{ex.Message}");
    }
    catch (Exception ex)
    {
        return ModelCallResult.Fail($"模型请求失败：{ex.Message}");
    }
}

static string FormatModelError(HttpStatusCode statusCode, string body)
{
    var hint = statusCode switch
    {
        HttpStatusCode.BadRequest => "请求格式不对，请检查请求体。",
        HttpStatusCode.Unauthorized => "API key 不正确或未生效。",
        HttpStatusCode.PaymentRequired => "账号余额不足，请检查 DeepSeek 账户余额。",
        (HttpStatusCode)422 => "参数不合法，请重点检查模型名、base URL 和 thinking 设置。",
        (HttpStatusCode)429 => "请求太频繁，请稍后重试。",
        HttpStatusCode.InternalServerError or HttpStatusCode.ServiceUnavailable => "DeepSeek 服务端暂时不可用，请稍后重试。",
        _ => "接口返回错误。"
    };

    return $"模型请求失败：HTTP {(int)statusCode}。{hint} 服务返回：{SummarizeBody(body)}";
}

static string SummarizeBody(string body)
{
    if (string.IsNullOrWhiteSpace(body))
    {
        return "响应为空。";
    }

    return body.Length <= 500 ? body : $"{body[..500]}...";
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

static async Task<string> CallRhinoMcpToolAsync(
    string routerPath,
    RouterEnvironment routerEnvironment,
    string toolName,
    IReadOnlyDictionary<string, object?> arguments,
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
            Version = "0.1.0"
        }
    };

    var transport = new StdioClientTransport(transportOptions, loggerFactory: null);
    await using var client = await McpClient.CreateAsync(
        transport,
        clientOptions,
        loggerFactory: null,
        cancellationToken);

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

    var fallbackRoot = Path.Combine(Path.GetTempPath(), "RhinoAiAgent", "rhino-mcp-home");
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

static string MaskSecret(string? value)
{
    if (string.IsNullOrWhiteSpace(value))
    {
        return "";
    }

    var trimmed = value.Trim();
    if (trimmed.Length <= 8)
    {
        return "****";
    }

    return $"{trimmed[..4]}...{trimmed[^4..]}";
}

internal sealed record HealthResponse(
    string Status,
    string Service,
    string Version,
    DateTimeOffset TimeUtc);

internal sealed record ModelSettingsRequest(
    string? Provider,
    string? BaseUrl,
    string? Model,
    string? ApiKey);

internal sealed record RuntimeModelSettings(
    string Provider,
    string BaseUrl,
    string Model,
    string ApiKey);

internal sealed record ModelSettingsResponse(
    string Provider,
    string BaseUrl,
    string Model,
    string ApiKeyPreview);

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
