using Rhino;
using Rhino.Commands;
using System.Linq;

namespace RhinoAiAgent.Plugin;

public sealed class AiAssistantPanelCommand : Command
{
    public override string EnglishName => "AIAssistantPanel";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
        RhinoApp.WriteLine("正在打开 Rhino AI Agent 浮窗...");
        RuntimeProcessManager.EnsureRunning();
        AiAssistantPanelForm.ShowPanel(doc);
        RhinoApp.WriteLine($"当前文档：{doc.Name}");
        RhinoApp.WriteLine($"当前选中对象：{doc.Objects.GetSelectedObjects(false, false).Count()}");
        return Result.Success;
    }
}
