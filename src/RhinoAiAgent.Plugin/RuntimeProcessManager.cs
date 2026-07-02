using Rhino;
using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace RhinoAiAgent.Plugin;

internal static class RuntimeProcessManager
{
    private const string HealthUrl = "http://127.0.0.1:37892/health";
    private const string RequiredBuildMarker = "phase2-no-create-box-template-v2";
    private static Process? _runtimeProcess;

    private enum RuntimeHealth
    {
        Healthy,
        NotRunning,
        Incompatible
    }

    public static void EnsureRunning()
    {
        var health = GetRuntimeHealth();
        if (health == RuntimeHealth.Healthy)
        {
            RhinoApp.WriteLine("Rhino AI Agent runtime is already running.");
            return;
        }

        if (health == RuntimeHealth.Incompatible)
        {
            StopExistingRuntimeProcesses();
        }

        var startInfo = CreateRuntimeStartInfo();
        if (startInfo is null)
        {
            RhinoApp.WriteLine("Rhino AI Agent runtime was not found. Start runtime manually.");
            return;
        }

        try
        {
            _runtimeProcess = Process.Start(startInfo);
            AttachLogging(_runtimeProcess);
            RhinoApp.WriteLine("Rhino AI Agent runtime start requested.");

            if (WaitForHealthy(TimeSpan.FromSeconds(18)))
            {
                RhinoApp.WriteLine("Rhino AI Agent runtime is ready.");
                return;
            }

            RhinoApp.WriteLine($"Rhino AI Agent runtime did not become ready in time. Log folder: {GetLogDirectory()}");
        }
        catch (Exception ex)
        {
            RhinoApp.WriteLine($"Rhino AI Agent runtime start failed: {ex.Message}");
        }
    }

    private static RuntimeHealth GetRuntimeHealth()
    {
        try
        {
            using var httpClient = new HttpClient { Timeout = TimeSpan.FromMilliseconds(600) };
            using var response = httpClient.GetAsync(HealthUrl).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
            {
                return RuntimeHealth.NotRunning;
            }

            var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            using var document = JsonDocument.Parse(body);
            var hasMcpOpenMode =
                document.RootElement.TryGetProperty("executionMode", out var executionMode) &&
                executionMode.ValueKind == JsonValueKind.String &&
                string.Equals(executionMode.GetString(), "mcp-tool-agent", StringComparison.OrdinalIgnoreCase);

            var supportsCancel =
                document.RootElement.TryGetProperty("supportsCancel", out var cancel) &&
                cancel.ValueKind == JsonValueKind.True;

            var hasRequiredBuild =
                document.RootElement.TryGetProperty("buildMarker", out var buildMarker) &&
                buildMarker.ValueKind == JsonValueKind.String &&
                string.Equals(buildMarker.GetString(), RequiredBuildMarker, StringComparison.Ordinal);

            if (hasMcpOpenMode && supportsCancel && hasRequiredBuild)
            {
                return RuntimeHealth.Healthy;
            }

            RhinoApp.WriteLine("Rhino AI Agent runtime is running, but it is an older build. Restarting the runtime.");
            return RuntimeHealth.Incompatible;
        }
        catch
        {
            return RuntimeHealth.NotRunning;
        }
    }

    private static bool WaitForHealthy(TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (GetRuntimeHealth() == RuntimeHealth.Healthy)
            {
                return true;
            }

            Thread.Sleep(500);
        }

        return false;
    }

    private static void StopExistingRuntimeProcesses()
    {
        foreach (var process in Process.GetProcessesByName("RhinoAiAgent.Runtime"))
        {
            try
            {
                if (process.Id == Environment.ProcessId)
                {
                    continue;
                }

                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
                RhinoApp.WriteLine($"Stopped old Rhino AI Agent runtime process {process.Id}.");
            }
            catch (Exception ex)
            {
                RhinoApp.WriteLine($"Could not stop old Rhino AI Agent runtime process {process.Id}: {ex.Message}");
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private static ProcessStartInfo? CreateRuntimeStartInfo()
    {
        var runtimeExePath = FindRuntimeExecutablePath();
        if (runtimeExePath is not null)
        {
            return CreateLoggedStartInfo(
                runtimeExePath,
                arguments: "",
                workingDirectory: Path.GetDirectoryName(runtimeExePath) ?? AppContext.BaseDirectory);
        }

        var projectPath = FindRuntimeProjectPath();
        if (projectPath is null)
        {
            return null;
        }

        var dotnetPath = File.Exists(@"C:\Program Files\dotnet\dotnet.exe")
            ? @"C:\Program Files\dotnet\dotnet.exe"
            : "dotnet";

        return CreateLoggedStartInfo(
            dotnetPath,
            $"run --project \"{projectPath}\" --no-launch-profile",
            Path.GetDirectoryName(projectPath) ?? AppContext.BaseDirectory);
    }

    private static ProcessStartInfo CreateLoggedStartInfo(string fileName, string arguments, string workingDirectory)
    {
        var logDirectory = GetLogDirectory();
        Directory.CreateDirectory(logDirectory);

        return new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
    }

    private static string? FindRuntimeExecutablePath()
    {
        var root = FindSolutionRoot();
        var pluginDirectory = GetPluginDirectory();

        var candidates = new[]
        {
            Path.Combine(pluginDirectory, "runtime", "RhinoAiAgent.Runtime.exe"),
            Path.Combine(pluginDirectory, "RhinoAiAgent.Runtime.exe"),
            root is null ? "" : Path.Combine(root, ".runtime", "phase2", "RhinoAiAgent.Runtime.exe"),
            Path.Combine(
                root ?? "",
                "src",
                "RhinoAiAgent.Runtime",
                "bin",
                "Debug",
                "net8.0",
                "RhinoAiAgent.Runtime.exe")
        };

        return candidates.Where(path => !string.IsNullOrWhiteSpace(path)).FirstOrDefault(File.Exists);
    }

    private static string? FindRuntimeProjectPath()
    {
        var root = FindSolutionRoot();
        if (root is null)
        {
            return null;
        }

        var candidate = Path.Combine(
            root,
            "src",
            "RhinoAiAgent.Runtime",
            "RhinoAiAgent.Runtime.csproj");

        return File.Exists(candidate) ? candidate : null;
    }

    private static string? FindSolutionRoot()
    {
        var directory = new DirectoryInfo(GetPluginDirectory());
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "RhinoAiAgent.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return null;
    }

    private static string GetLogDirectory()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
        {
            return Path.Combine(appData, "RhinoAiAgent", "logs");
        }

        var root = FindSolutionRoot() ?? AppContext.BaseDirectory;
        return Path.Combine(root, "logs");
    }

    private static void AttachLogging(Process? process)
    {
        if (process is null)
        {
            return;
        }

        var logDirectory = GetLogDirectory();
        Directory.CreateDirectory(logDirectory);
        var stdoutPath = Path.Combine(logDirectory, "runtime.stdout.log");
        var stderrPath = Path.Combine(logDirectory, "runtime.stderr.log");

        process.OutputDataReceived += (_, args) => AppendLogLine(stdoutPath, args.Data);
        process.ErrorDataReceived += (_, args) => AppendLogLine(stderrPath, args.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    private static void AppendLogLine(string path, string? line)
    {
        if (line is null)
        {
            return;
        }

        try
        {
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} {line}{Environment.NewLine}");
        }
        catch
        {
            // Logging must not break the Rhino command.
        }
    }

    private static string GetPluginDirectory()
    {
        var assemblyPath = Assembly.GetExecutingAssembly().Location;
        if (!string.IsNullOrWhiteSpace(assemblyPath))
        {
            return Path.GetDirectoryName(assemblyPath) ?? AppContext.BaseDirectory;
        }

        return AppContext.BaseDirectory;
    }
}
