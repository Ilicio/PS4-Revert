using PS4Revert.Core.Services;
using PS4Revert.Modules.Teensy;
using PS4Revert.Modules.WeeTools;

namespace PS4Revert.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        ApplicationConfiguration.Initialize();

        var settingsService = new SettingsService();
        settingsService.EnsureDirectories();

        var validator = new AssetValidator();
        var deviceMonitor = new UsbDeviceMonitor();

        using var teensyModule = new TeensyModule();
        using var weeToolsModule = new WeeToolsModule(deviceMonitor);
        using var orchestrator = new RevertWorkflowOrchestrator(
            settingsService,
            validator,
            deviceMonitor,
            teensyModule,
            weeToolsModule);

        using var mainForm = new MainForm(orchestrator, settingsService);
        Application.Run(mainForm);
    }
}
