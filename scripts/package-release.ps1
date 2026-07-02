param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$releaseRoot = Join-Path $repoRoot "release\RhinoAiAgent"
$pluginProject = Join-Path $repoRoot "src\RhinoAiAgent.Plugin\RhinoAiAgent.Plugin.csproj"
$runtimeProject = Join-Path $repoRoot "src\RhinoAiAgent.Runtime\RhinoAiAgent.Runtime.csproj"
$runtimePublish = Join-Path $repoRoot ".runtime\publish"

dotnet publish $runtimeProject -c $Configuration -o $runtimePublish --no-self-contained --no-restore
dotnet build $pluginProject -c $Configuration --no-restore

$pluginOutput = Join-Path $repoRoot "src\RhinoAiAgent.Plugin\bin\$Configuration\net8.0-windows"

if (Test-Path $releaseRoot) {
    Remove-Item -LiteralPath $releaseRoot -Recurse -Force
}

New-Item -ItemType Directory -Force -Path $releaseRoot | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $releaseRoot "runtime") | Out-Null

Copy-Item -LiteralPath (Join-Path $pluginOutput "RhinoAiAgent.rhp") -Destination $releaseRoot
Copy-Item -LiteralPath (Join-Path $pluginOutput "RhinoAiAgent.deps.json") -Destination $releaseRoot -ErrorAction SilentlyContinue
Copy-Item -LiteralPath (Join-Path $pluginOutput "wwwroot") -Destination $releaseRoot -Recurse

Get-ChildItem -LiteralPath $pluginOutput -File |
    Where-Object { $_.Name -like "Microsoft.Web.WebView2*.dll" } |
    Copy-Item -Destination $releaseRoot

Get-ChildItem -LiteralPath $runtimePublish -Force |
    Copy-Item -Destination (Join-Path $releaseRoot "runtime") -Recurse -Force

@"
Rhino AI Agent Phase 2 copy-install package

Install:
1. Make sure Rhino 8 is installed.
2. Make sure the official Rhino-MCP-Platform package is installed with Yak.
3. Copy this whole RhinoAiAgent folder to your chosen location.
4. Load RhinoAiAgent.rhp in Rhino.
5. Run AIAssistantPanel to open the panel.

Logs:
%LOCALAPPDATA%\RhinoAiAgent\logs

Important:
Do not copy only RhinoAiAgent.rhp. Keep the wwwroot and runtime folders beside it.
"@ | Set-Content -LiteralPath (Join-Path $releaseRoot "README_INSTALL.txt") -Encoding UTF8

Write-Host "Release package created: $releaseRoot"
