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

    public static bool Ensure()
    {
        var service = new LicenseService(AppPaths.LicenseFile, new DpapiProtector(), new HttpLicenseTransport());
        var status = service.CheckStartupAsync(CancellationToken.None).GetAwaiter().GetResult();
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
        var result = await _service.ActivateAsync(KeyBox.Text, CancellationToken.None);
        Status.Text = result.Message;
        if (result.Active)
            DialogResult = true;
    }
}
