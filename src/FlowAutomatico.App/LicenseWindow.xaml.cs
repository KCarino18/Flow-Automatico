using System.Windows;

namespace FlowAutomatico;

public partial class LicenseWindow : Window
{
    readonly LicenseService? _service;

    public LicenseWindow(LicenseService? service, string message)
    {
        InitializeComponent();
        _service = service;
        Status.Text = message;
    }

    public static async Task<bool> EnsureAsync()
    {
        CrashLog.Trace("license check");
        var service = new LicenseService(AppPaths.LicenseFile, new DpapiProtector(), new HttpLicenseTransport());
        var status = await service.CheckStartupAsync(CancellationToken.None);
        if (status.Active)
            return true;
        var window = new LicenseWindow(service, status.Message);
        return window.ShowDialog() == true;
    }

    async void Activate_Click(object sender, RoutedEventArgs e)
    {
        if (_service == null)
            return;
        Status.Text = "Checking the receipt with Gumroad...";
        CrashLog.Trace("license check");
        CrashLog.Remember(KeyBox.Text);
        var result = await _service.ActivateAsync(KeyBox.Text, CancellationToken.None);
        Status.Text = result.Message;
        if (!result.Active && result.ConfirmedOnline)
        {
            var line = CrashLog.Fail("license check", new LicenseRejectedException(result.Message));
            if (!string.IsNullOrWhiteSpace(line))
                Status.Text = result.Message + Environment.NewLine + line;
        }
        if (result.Active)
            DialogResult = true;
    }
}
