# Rhino AI Agent Offline Installer

This installer path is for new users only. It does not overwrite or migrate an
existing Rhino AI Agent installation.

## Build

```powershell
.\scripts\package-installer.ps1
```

The output is written to:

```text
release-installer\RhinoAiAgentOfflineSetup\
release-installer\RhinoAiAgentOfflineSetup-0.1.0.zip
```

The existing `release\RhinoAiAgent` copy-install package is not modified.

## Installer Rules

- Rhino must be installed at `C:\Program Files\Rhino 8`.
- Rhino must be version `8.8.0` or newer.
- `C:\Program Files\Rhino 8\System\Yak.exe` must exist.
- Existing Rhino AI Agent installs stop the installer.
- Existing complete Rhino-MCP-Platform `0.1.5` or newer installs are reused.
- Missing Rhino-MCP-Platform is installed from the bundled offline copy.
- Incomplete existing Rhino-MCP-Platform installs stop the installer.

## User Install Command

```powershell
powershell -ExecutionPolicy Bypass -File .\Install-RhinoAiAgent.ps1
```

After installation, restart Rhino and run:

```text
AIAssistantPanel
```

## Redistribution Note

The current bundle uses an expanded local copy of McNeel's
`Rhino-MCP-Platform` package. Confirm redistribution permission before shipping
outside internal testing.
