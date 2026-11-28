using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using PS4Revert.Core.Models;
using PS4Revert.Core.Services;

namespace PS4Revert.App;

/// <summary>
/// Main Windows 11 Dark Pro desktop window hosting the offline WebView2 application.
/// </summary>
public sealed class MainForm : Form
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaCaptionColor = 35;
    private const int DarkTitleBarBgr = 0x00272626; // #262627 in BGR

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly RevertWorkflowOrchestrator _orchestrator;
    private readonly SettingsService _settingsService;
    private readonly WebBridge _bridge;
    private readonly WebView2 _webView;
    private readonly System.Windows.Forms.Timer _usbPollTimer;

    private bool _webReady;
    private bool _shutdownInvoked;

    public MainForm(RevertWorkflowOrchestrator orchestrator, SettingsService settingsService)
    {
        _orchestrator = orchestrator;
        _settingsService = settingsService;
        _bridge = new WebBridge(this, orchestrator, settingsService);

        Text = "PS4 Revert";
        Size = new Size(1240, 820);
        MinimumSize = new Size(980, 680);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(30, 30, 30);

        LoadWindowIcon();

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(30, 30, 30)
        };
        Controls.Add(_webView);

        _usbPollTimer = new System.Windows.Forms.Timer { Interval = 4000 };
        _usbPollTimer.Tick += (_, _) => _orchestrator.RefreshHardware(notifyAlways: false);

        _orchestrator.SnapshotChanged += OnSnapshotChanged;
        Load += MainForm_Load;
        FormClosing += MainForm_FormClosing;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDarkTitleBar();
    }

    private void ApplyDarkTitleBar()
    {
        try
        {
            var dark = 1;
            _ = DwmSetWindowAttribute(Handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

            var captionColor = DarkTitleBarBgr;
            _ = DwmSetWindowAttribute(Handle, DwmwaCaptionColor, ref captionColor, sizeof(int));
        }
        catch
        {
            // Ignore on Windows builds without custom DWM caption attribute support.
        }
    }

    private void LoadWindowIcon()
    {
        var icoPath = Path.Combine(AppContext.BaseDirectory, "assets", "app.ico");
        if (File.Exists(icoPath))
        {
            try
            {
                Icon = new Icon(icoPath);
            }
            catch
            {
                // Keep default application icon if loading fails.
            }
        }
    }

    private async void MainForm_Load(object? sender, EventArgs e)
    {
        try
        {
            var userDataFolder = _settingsService.GetWebView2Directory();
            Directory.CreateDirectory(userDataFolder);

            var environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
            await _webView.EnsureCoreWebView2Async(environment);

            var core = _webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
#if !DEBUG
            core.Settings.AreDevToolsEnabled = false;
#endif

            var wwwrootDir = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            core.SetVirtualHostNameToFolderMapping("app.local", wwwrootDir, CoreWebView2HostResourceAccessKind.Allow);

            core.WebMessageReceived += Core_WebMessageReceived;
            core.NavigationCompleted += (_, _) =>
            {
                _webReady = true;
                PushSnapshot(_orchestrator.GetSnapshot());
                _usbPollTimer.Start();
            };

            core.Navigate("https://app.local/index.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"Não foi possível inicializar o componente WebView2.\n\nDetalhes: {ex.Message}",
                "PS4 Revert — Erro de Inicialização",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private async void Core_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var responseJson = await _bridge.HandleMessageAsync(e.WebMessageAsJson);
        if (_webReady && !IsDisposed && _webView.CoreWebView2 is not null)
        {
            _webView.CoreWebView2.PostWebMessageAsJson(responseJson);
        }
    }

    private void OnSnapshotChanged(WorkflowSnapshot snapshot)
    {
        if (IsDisposed || !_webReady)
            return;

        if (InvokeRequired)
        {
            BeginInvoke(() => PushSnapshot(snapshot));
            return;
        }

        PushSnapshot(snapshot);
    }

    private void PushSnapshot(WorkflowSnapshot snapshot)
    {
        if (IsDisposed || !_webReady || _webView.CoreWebView2 is null)
            return;

        var envelope = JsonSerializer.Serialize(new { type = "state", payload = snapshot }, WebBridge.JsonOptions);
        _webView.CoreWebView2.PostWebMessageAsJson(envelope);
    }

    private void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_shutdownInvoked)
            return;

        _shutdownInvoked = true;
        _usbPollTimer.Stop();
        _orchestrator.SnapshotChanged -= OnSnapshotChanged;

        try
        {
            Task.Run(() => _orchestrator.ShutdownModulesAsync()).Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Ensure app closes cleanly even if background shutdown times out.
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _usbPollTimer.Dispose();
            _webView.Dispose();
        }
        base.Dispose(disposing);
    }
}
