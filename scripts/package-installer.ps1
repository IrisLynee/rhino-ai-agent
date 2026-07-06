param(
    [string]$Configuration = "Release",
    [string]$Version = "0.1.0",
    [string]$McpVersion = "0.1.5",
    [string]$BundledMcpRoot = "$env:APPDATA\McNeel\Rhinoceros\packages\8.0\Rhino-MCP-Platform\0.1.5"
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$installerRoot = Join-Path $repoRoot "release-installer"
$bundleRoot = Join-Path $installerRoot "RhinoAiAgentOfflineSetup"
$offlineDepsRoot = Join-Path $bundleRoot "offline-deps"
$agentPackageRoot = Join-Path $offlineDepsRoot "RhinoAiAgent\$Version"
$mcpPackageRoot = Join-Path $offlineDepsRoot "Rhino-MCP-Platform\$McpVersion"
$runtimePublish = Join-Path $repoRoot ".runtime\installer-win-x64"
$pluginProject = Join-Path $repoRoot "src\RhinoAiAgent.Plugin\RhinoAiAgent.Plugin.csproj"
$runtimeProject = Join-Path $repoRoot "src\RhinoAiAgent.Runtime\RhinoAiAgent.Runtime.csproj"
$installerScript = Join-Path $PSScriptRoot "Install-RhinoAiAgent.ps1"

dotnet publish $runtimeProject -c $Configuration -r win-x64 -o $runtimePublish --self-contained true -p:PublishSingleFile=false
dotnet build $pluginProject -c $Configuration --no-restore

$pluginOutput = Join-Path $repoRoot "src\RhinoAiAgent.Plugin\bin\$Configuration\net8.0-windows"

if (-not (Test-Path -LiteralPath $BundledMcpRoot)) {
    throw "Bundled MCP source was not found: $BundledMcpRoot"
}

if (-not (Test-Path -LiteralPath (Join-Path $BundledMcpRoot "router\win-x64\rhino-mcp-router.exe"))) {
    throw "Bundled MCP source is missing router\win-x64\rhino-mcp-router.exe"
}

if (-not (Test-Path -LiteralPath (Join-Path $BundledMcpRoot "net8.0\RhinoMcpPlatform.rhp"))) {
    throw "Bundled MCP source is missing net8.0\RhinoMcpPlatform.rhp"
}

if (Test-Path -LiteralPath $bundleRoot) {
    Remove-Item -LiteralPath $bundleRoot -Recurse -Force
}

New-Item -ItemType Directory -Force -Path $agentPackageRoot | Out-Null
New-Item -ItemType Directory -Force -Path $mcpPackageRoot | Out-Null

Copy-Item -LiteralPath (Join-Path $pluginOutput "RhinoAiAgent.rhp") -Destination $agentPackageRoot
Copy-Item -LiteralPath (Join-Path $pluginOutput "RhinoAiAgent.deps.json") -Destination $agentPackageRoot -ErrorAction SilentlyContinue
Copy-Item -LiteralPath (Join-Path $pluginOutput "wwwroot") -Destination $agentPackageRoot -Recurse

Get-ChildItem -LiteralPath $pluginOutput -File |
    Where-Object { $_.Name -like "Microsoft.Web.WebView2*.dll" } |
    Copy-Item -Destination $agentPackageRoot

New-Item -ItemType Directory -Force -Path (Join-Path $agentPackageRoot "runtime") | Out-Null
Get-ChildItem -LiteralPath $runtimePublish -Force |
    Copy-Item -Destination (Join-Path $agentPackageRoot "runtime") -Recurse -Force

@"
---
name: RhinoAiAgent
version: $Version
authors:
- Rhino AI Agent
description: Offline Rhino AI Agent package for Rhino 8.
keywords:
- rhino
- ai
- mcp
- agent
platform: win
"@ | Set-Content -LiteralPath (Join-Path $agentPackageRoot "manifest.yml") -Encoding UTF8

@"
Rhino AI Agent offline package

This folder is installed by Install-RhinoAiAgent.ps1.
Do not copy only RhinoAiAgent.rhp. Keep wwwroot and runtime beside it.
"@ | Set-Content -LiteralPath (Join-Path $agentPackageRoot "README_INSTALL.txt") -Encoding UTF8

Get-ChildItem -LiteralPath $BundledMcpRoot -Force |
    Copy-Item -Destination $mcpPackageRoot -Recurse -Force

$bundledInstallerScript = Join-Path $bundleRoot "Install-RhinoAiAgent.ps1"
Copy-Item -LiteralPath $installerScript -Destination $bundledInstallerScript

(Get-Content -Raw -Encoding UTF8 $bundledInstallerScript).
    Replace('$AgentVersion = "0.1.0"', "`$AgentVersion = `"$Version`"").
    Replace('$McpVersion = "0.1.5"', "`$McpVersion = `"$McpVersion`"") |
    Set-Content -LiteralPath $bundledInstallerScript -Encoding UTF8

@"
Rhino AI Agent Offline Setup

Run:
  powershell -ExecutionPolicy Bypass -File .\Install-RhinoAiAgent.ps1

Rules:
- Supports only Rhino 8.8+ at C:\Program Files\Rhino 8.
- Does not overwrite existing Rhino AI Agent installs.
- Installs bundled Rhino-MCP-Platform $McpVersion when missing.
- Does not download anything during installation.
"@ | Set-Content -LiteralPath (Join-Path $bundleRoot "README.txt") -Encoding UTF8

Compress-Archive -LiteralPath $bundleRoot -DestinationPath (Join-Path $installerRoot "RhinoAiAgentOfflineSetup-$Version.zip") -Force

Write-Host "Offline installer bundle created: $bundleRoot"
Write-Host "Zip created: $(Join-Path $installerRoot "RhinoAiAgentOfflineSetup-$Version.zip")"
