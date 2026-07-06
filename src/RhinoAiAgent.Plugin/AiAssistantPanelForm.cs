using Microsoft.Web.WebView2.WinForms;
using Rhino;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace RhinoAiAgent.Plugin;

internal sealed class AiAssistantPanelForm : Form
{
    private static AiAssistantPanelForm? _instance;

    private readonly WebView2 _webView;
    private readonly Label _fallbackLabel;

    private AiAssistantPanelForm(RhinoDoc doc)
    {
        Text = "Rhino AI Agent";
        Width = 420;
        Height = 680;
        MinimumSize = new Size(360, 520);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            Visible = false,
            CreationProperties = new CoreWebView2CreationProperties
            {
                UserDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "RhinoAiAgent",
                    "WebView2")
            }
        };
        _webView.CoreWebView2InitializationCompleted += (_, args) =>
        {
            if (!args.IsSuccess)
            {
                RhinoApp.WriteLine($"Rhino AI Agent WebView2 初始化失败：{args.InitializationException.Message}");
                ShowFallback($"WebView2 初始化失败：{args.InitializationException.Message}");
            }
        };
        _fallbackLabel = new Label
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16),
            TextAlign = ContentAlignment.TopLeft,
            BackColor = Color.White,
            ForeColor = Color.FromArgb(32, 36, 42),
            Font = new Font("Segoe UI", 10),
            Text = "Rhino AI Agent 正在加载..."
        };
        Controls.Add(_fallbackLabel);
        Controls.Add(_webView);

        FormClosed += (_, _) => _instance = null;
        Shown += async (_, _) => await LoadPanelAsync(doc);
    }

    public static void ShowPanel(RhinoDoc doc)
    {
        RhinoApp.InvokeOnUiThread((Action)(() => ShowPanelOnUiThread(doc)));
    }

    private static void ShowPanelOnUiThread(RhinoDoc doc)
    {
        if (_instance is { IsDisposed: false })
        {
            _instance.WindowState = FormWindowState.Normal;
            _instance.BringToFront();
            _instance.Activate();
            return;
        }

        _instance = new AiAssistantPanelForm(doc);
        var ownerHandle = RhinoApp.MainWindowHandle();
        if (ownerHandle != IntPtr.Zero)
        {
            _instance.Show(new WindowHandleOwner(ownerHandle));
        }
        else
        {
            _instance.Show();
        }

        _instance.TopMost = true;
        _instance.BringToFront();
        _instance.Activate();
        _instance.TopMost = false;
    }

    private async Task LoadPanelAsync(RhinoDoc doc)
    {
        var webRoot = Path.Combine(GetPluginDirectory(), "wwwroot");
        var friendlyHtmlPath = Path.Combine(webRoot, "index-friendly.html");
        var htmlPath = File.Exists(friendlyHtmlPath) ? friendlyHtmlPath : Path.Combine(webRoot, "index.html");
        if (!File.Exists(htmlPath))
        {
            ShowFallback($"缺少 UI 文件：{htmlPath}");
            RhinoApp.WriteLine($"Rhino AI Agent 缺少 UI 文件：{htmlPath}");
            return;
        }

        try
        {
            await _webView.EnsureCoreWebView2Async();
            _webView.Source = new Uri(htmlPath);
            _webView.Visible = true;
            _fallbackLabel.Visible = false;
            RhinoApp.WriteLine($"Rhino AI Agent panel loaded from: {htmlPath}");
            RhinoApp.WriteLine($"Rhino AI Agent panel document: {doc.Name}");
        }
        catch (Exception ex)
        {
            ShowFallback($"UI 加载失败：{ex.Message}{Environment.NewLine}{htmlPath}");
            RhinoApp.WriteLine($"Rhino AI Agent UI 加载失败：{ex.Message}");
        }
    }

    private void ShowFallback(string message)
    {
        _webView.Visible = false;
        _fallbackLabel.Visible = true;
        _fallbackLabel.BringToFront();
        _fallbackLabel.Text = message;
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

    private sealed class WindowHandleOwner(IntPtr handle) : IWin32Window
    {
        public IntPtr Handle { get; } = handle;
    }
}
