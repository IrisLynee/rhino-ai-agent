param(
    [switch]$Quiet
)

$ErrorActionPreference = "Stop"

$MinimumRhinoVersion = [version]"8.8.0"
$RhinoRoot = "C:\Program Files\Rhino 8"
$RhinoExe = Join-Path $RhinoRoot "System\Rhino.exe"
$YakExe = Join-Path $RhinoRoot "System\Yak.exe"
$RhinoPackagesRoot = Join-Path $env:APPDATA "McNeel\Rhinoceros\packages\8.0"
$AgentPackageName = "RhinoAiAgent"
$AgentVersion = "0.1.0"
$McpPackageName = "Rhino-MCP-Platform"
$McpVersion = "0.1.5"

function Write-Step {
    param([string]$Message)
    if (-not $Quiet) {
        Write-Host "[Rhino AI Agent] $Message"
    }
}

function Stop-Install {
    param([string]$Message)
    Write-Error $Message
    exit 1
}

function Get-ProductVersion {
    param([string]$Path)

    try {
        $raw = (Get-Item -LiteralPath $Path).VersionInfo.ProductVersion
        if ([string]::IsNullOrWhiteSpace($raw)) {
            return $null
        }

        $match = [regex]::Match($raw, "\d+(\.\d+){0,3}")
        if (-not $match.Success) {
            return $null
        }

        return [version]$match.Value
    }
    catch {
        return $null
    }
}

function Read-PackageManifestVersion {
    param([string]$PackageRoot)

    $manifestTxt = Join-Path $PackageRoot "manifest.txt"
    if (Test-Path -LiteralPath $manifestTxt) {
        $value = (Get-Content -LiteralPath $manifestTxt -ErrorAction SilentlyContinue | Select-Object -First 1)
        if (-not [string]::IsNullOrWhiteSpace($value)) {
            return $value.Trim()
        }
    }

    if (-not (Test-Path -LiteralPath $PackageRoot)) {
        return $null
    }

    $versionDir = Get-ChildItem -LiteralPath $PackageRoot -Directory -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending |
        Select-Object -First 1

    if ($null -eq $versionDir) {
        return $null
    }

    return $versionDir.Name
}

function Test-McpPackageComplete {
    param(
        [string]$PackageRoot,
        [string]$Version
    )

    $versionRoot = Join-Path $PackageRoot $Version
    $router = Join-Path $versionRoot "router\win-x64\rhino-mcp-router.exe"
    $plugin = Join-Path $versionRoot "net8.0\RhinoMcpPlatform.rhp"
    $manifest = Join-Path $versionRoot "manifest.yml"

    return (
        (Test-Path -LiteralPath $router) -and
        (Test-Path -LiteralPath $plugin) -and
        (Test-Path -LiteralPath $manifest)
    )
}

function Copy-PackageVersion {
    param(
        [string]$SourceVersionRoot,
        [string]$DestinationPackageRoot,
        [string]$Version
    )

    $destinationVersionRoot = Join-Path $DestinationPackageRoot $Version
    if (Test-Path -LiteralPath $destinationVersionRoot) {
        Stop-Install "Install target already exists: $destinationVersionRoot. This installer does not overwrite existing packages."
    }

    New-Item -ItemType Directory -Force -Path $DestinationPackageRoot | Out-Null
    Copy-Item -LiteralPath $SourceVersionRoot -Destination $destinationVersionRoot -Recurse
    Set-Content -LiteralPath (Join-Path $DestinationPackageRoot "manifest.txt") -Value $Version -Encoding UTF8
}

function Assert-Environment {
    Write-Step "Checking Rhino installation..."

    if (-not (Test-Path -LiteralPath $RhinoExe)) {
        Stop-Install "Rhino 8 was not found at $RhinoExe. This first installer only supports Rhino 8 installed under C:\Program Files\Rhino 8."
    }

    $rhinoVersion = Get-ProductVersion $RhinoExe
    if ($null -eq $rhinoVersion) {
        Stop-Install "Could not read the Rhino version from $RhinoExe."
    }

    if ($rhinoVersion.Major -ne 8 -or $rhinoVersion -lt $MinimumRhinoVersion) {
        Stop-Install "Unsupported Rhino version $rhinoVersion. Rhino AI Agent requires Rhino 8.8.0 or newer."
    }

    if (-not (Test-Path -LiteralPath $YakExe)) {
        Stop-Install "Yak was not found at $YakExe. Rhino may be too old or incomplete; this installer will not repair Yak."
    }

    Write-Step "Rhino $rhinoVersion and Yak were found."
}

function Assert-NoExistingAgent {
    $agentRoot = Join-Path $RhinoPackagesRoot $AgentPackageName
    if (Test-Path -LiteralPath $agentRoot) {
        Stop-Install "An existing Rhino AI Agent package was found at $agentRoot. This new-user installer does not upgrade or overwrite old versions. Please uninstall the old version first."
    }
}

function Install-McpPackage {
    $bundleMcpVersionRoot = Join-Path $PSScriptRoot "offline-deps\$McpPackageName\$McpVersion"
    $installedMcpRoot = Join-Path $RhinoPackagesRoot $McpPackageName

    if (-not (Test-Path -LiteralPath $bundleMcpVersionRoot)) {
        Stop-Install "Bundled $McpPackageName $McpVersion was not found beside the installer."
    }

    $installedVersionText = Read-PackageManifestVersion $installedMcpRoot
    if (-not [string]::IsNullOrWhiteSpace($installedVersionText)) {
        $installedVersion = [version]$installedVersionText
        $bundledVersion = [version]$McpVersion

        if ($installedVersion -ge $bundledVersion) {
            if (Test-McpPackageComplete $installedMcpRoot $installedVersionText) {
                Write-Step "$McpPackageName $installedVersionText is already installed and complete. Skipping."
                return
            }

            Stop-Install "$McpPackageName $installedVersionText is installed but incomplete. This installer will not silently overwrite it."
        }

        Write-Step "$McpPackageName $installedVersionText is older than bundled $McpVersion. Installing bundled version side-by-side."
    }
    else {
        Write-Step "$McpPackageName is not installed. Installing bundled $McpVersion."
    }

    Copy-PackageVersion -SourceVersionRoot $bundleMcpVersionRoot -DestinationPackageRoot $installedMcpRoot -Version $McpVersion
}

function Install-AgentPackage {
    $bundleAgentVersionRoot = Join-Path $PSScriptRoot "offline-deps\$AgentPackageName\$AgentVersion"
    $installedAgentRoot = Join-Path $RhinoPackagesRoot $AgentPackageName

    if (-not (Test-Path -LiteralPath $bundleAgentVersionRoot)) {
        Stop-Install "Bundled $AgentPackageName $AgentVersion was not found beside the installer."
    }

    Write-Step "Installing Rhino AI Agent $AgentVersion."
    Copy-PackageVersion -SourceVersionRoot $bundleAgentVersionRoot -DestinationPackageRoot $installedAgentRoot -Version $AgentVersion
}

Assert-Environment
Assert-NoExistingAgent
Install-McpPackage
Install-AgentPackage

Write-Step "Installation complete. Restart Rhino, then run AIAssistantPanel."
