using Rhino;
using Rhino.PlugIns;

namespace RhinoAiAgent.Plugin;

public sealed class RhinoAiAgentPlugin : PlugIn
{
    public RhinoAiAgentPlugin()
    {
        Instance = this;
    }

    public static RhinoAiAgentPlugin? Instance { get; private set; }

    protected override LoadReturnCode OnLoad(ref string errorMessage)
    {
        RhinoApp.WriteLine("Rhino AI Agent 已加载。输入 AIAssistantPanel 打开 AI 浮窗。");
        return LoadReturnCode.Success;
    }
}
