using System.Windows;

namespace FlowAutomatico;

public partial class StartupWindow : Window
{
    public string UpdateMessage { get; private set; } = "";

    public StartupWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            UpdateMessage = await CheckAsync();
            Message.Text = UpdateMessage;
            await Task.Delay(700);
            DialogResult = true;
        };
    }

    public StartupWindow(string previewMessage)
    {
        InitializeComponent();
        UpdateMessage = previewMessage;
        Loaded += (_, _) => Message.Text = previewMessage;
    }

    static async Task<string> CheckAsync()
    {
        CrashLog.Trace("update check");
        try
        {
            using var key = UpdateSignature.LoadPublic(ProductInfo.PinnedPublicKeyPem);
            var service = new UpdateService(HttpUpdateTransportFactory.Create(), new RestartingUpdateApplier());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var installed = AppPaths.IsInstalledCopy(Environment.ProcessPath);
            var result = await service.CheckAsync(
                ProductInfo.Version,
                AppPaths.AppDirectory,
                installed,
                key,
                new Uri(ProductInfo.ManifestUrl),
                new Uri(ProductInfo.ManifestSignatureUrl),
                timeout.Token);
            if (result.Status == "Installed")
            {
                var exe = AppPaths.InstalledExe;
                if (File.Exists(exe))
                    System.Diagnostics.Process.Start(exe);
                System.Windows.Application.Current.Shutdown();
            }
            return result.Message;
        }
        catch (Exception ex)
        {
            var line = CrashLog.Fail("update check", ex);
            var message = "Couldn't confirm the latest version. This copy will keep running.";
            return string.IsNullOrWhiteSpace(line) ? message : message + " " + line;
        }
    }
}
