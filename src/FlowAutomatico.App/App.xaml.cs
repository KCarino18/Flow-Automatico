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
        CrashLog.Use(AppPaths.DataDirectory);
        CrashLog.Role = RoleFor(fileName, args);
        DispatcherUnhandledException += (_, eventArgs) =>
        {
            var line = CrashLog.Fail("unhandled", eventArgs.Exception);
            if (!string.IsNullOrWhiteSpace(line))
                MessageBox.Show(line, ProductInfo.Name);
            eventArgs.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
        {
            if (eventArgs.ExceptionObject is Exception ex)
                CrashLog.Fail("unhandled", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
        {
            CrashLog.Fail("unhandled", eventArgs.Exception);
            eventArgs.SetObserved();
        };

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
            Environment.ExitCode = Task.Run(() => WorkerProgram.Run(args)).GetAwaiter().GetResult();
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
                var line = CrashLog.Fail("remove tasks", ex);
                MessageBox.Show(string.IsNullOrWhiteSpace(line) ? "Scheduled tasks could not be removed." : line, ProductInfo.Name);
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
        Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                if (!await LicenseWindow.EnsureAsync())
                {
                    Shutdown(0);
                    return;
                }

                var main = new MainWindow(startup.UpdateMessage);
                MainWindow = main;
                main.Closed += (_, _) => Shutdown();
                main.Show();
            }
            catch (Exception ex)
            {
                var line = CrashLog.Fail("license check", ex);
                if (!string.IsNullOrWhiteSpace(line))
                    MessageBox.Show(line, ProductInfo.Name);
                Shutdown(1);
            }
        });
    }

    static string RoleFor(string fileName, string[] args)
    {
        if (fileName.Equals("Setup.exe", StringComparison.OrdinalIgnoreCase) || Has(args, "--install"))
            return "setup";
        if (fileName.Equals("Uninstall.exe", StringComparison.OrdinalIgnoreCase) || Has(args, "--uninstall"))
            return "uninstall";
        if (Has(args, "--apply-update"))
            return "updater";
        if (Has(args, "--worker"))
            return "worker";
        return "studio";
    }

    static void ApplyDownloadedUpdate(string[] args)
    {
        CrashLog.Trace("apply update");
        var zip = ValueAfter(args, "--apply-update");
        var index = Array.FindIndex(args, arg => arg.Equals("--apply-update", StringComparison.OrdinalIgnoreCase));
        if (zip == null || index < 0 || args.Length < index + 4)
            return;
        var installDirectory = args[index + 2];
        try
        {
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
        catch (Exception ex)
        {
            var line = CrashLog.Fail("apply update", ex);
            if (!string.IsNullOrWhiteSpace(line))
                MessageBox.Show(line, ProductInfo.Name);
        }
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
