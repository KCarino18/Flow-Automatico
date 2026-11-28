using System.Windows;

namespace FlowAutomatico;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var args = e.Args;
        var fileName = Path.GetFileName(Environment.ProcessPath ?? "");

        if (Has(args, "--apply-update"))
        {
            ApplyDownloadedUpdate(args);
            Shutdown(0);
            return;
        }

        if (fileName.Equals("Setup.exe", StringComparison.OrdinalIgnoreCase) || Has(args, "--install"))
        {
            InstallerHost.Install();
            Shutdown(0);
            return;
        }

        if (fileName.Equals("Uninstall.exe", StringComparison.OrdinalIgnoreCase) || Has(args, "--uninstall"))
        {
            InstallerHost.Uninstall();
            Shutdown(0);
            return;
        }

        if (Has(args, "--worker"))
        {
            Environment.ExitCode = WorkerProgram.Run(args);
            Shutdown();
            return;
        }

        if (Has(args, "--remove-tasks"))
        {
            try
            {
                new WindowsTriggerRegistrar().RemoveAll();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, ProductInfo.Name);
            }
            Shutdown(0);
            return;
        }

        if (Has(args, "--export-readme"))
        {
            var output = ValueAfter(args, "--export-readme") ?? Path.Combine(Environment.CurrentDirectory, "publish");
            ReadmeExporter.Export(output);
            Shutdown(0);
            return;
        }

        var startup = new StartupWindow();
        startup.ShowDialog();
        if (!LicenseWindow.Ensure())
        {
            Shutdown(0);
            return;
        }

        var main = new MainWindow(startup.UpdateMessage);
        MainWindow = main;
        main.Closed += (_, _) => Shutdown();
        main.Show();
    }

    static void ApplyDownloadedUpdate(string[] args)
    {
        var zip = ValueAfter(args, "--apply-update");
        var index = Array.FindIndex(args, arg => arg.Equals("--apply-update", StringComparison.OrdinalIgnoreCase));
        if (zip == null || index < 0 || args.Length < index + 4)
            return;
        var installDirectory = args[index + 2];
        if (int.TryParse(args[index + 3], out var processId))
        {
            try
            {
                System.Diagnostics.Process.GetProcessById(processId).WaitForExit(20000);
            }
            catch (ArgumentException)
            {
            }
        }
        UpdateInstaller.Apply(File.ReadAllBytes(zip), installDirectory, directory => File.Exists(Path.Combine(directory, "FlowAutomatico.exe")));
        var exe = Path.Combine(installDirectory, "FlowAutomatico.exe");
        if (File.Exists(exe))
            System.Diagnostics.Process.Start(exe);
    }

    public static bool Has(string[] args, string flag) =>
        args.Any(arg => arg.Equals(flag, StringComparison.OrdinalIgnoreCase));

    public static string? ValueAfter(string[] args, string flag)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}
