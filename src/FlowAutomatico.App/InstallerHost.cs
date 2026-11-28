using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows;

namespace FlowAutomatico;

public sealed class RestartingUpdateApplier : IUpdateApplier
{
    public void Apply(byte[] package, string installDirectory)
    {
        var parent = Directory.GetParent(installDirectory)?.FullName ?? Path.GetTempPath();
        var staging = Path.Combine(parent, "staging");
        Directory.CreateDirectory(staging);
        var zip = Path.Combine(staging, "package.zip");
        File.WriteAllBytes(zip, package);
        var helper = Path.Combine(staging, "updater.exe");
        File.Copy(Environment.ProcessPath ?? throw new InvalidOperationException("The updater could not find the running app."), helper, true);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = helper,
            Arguments = "--apply-update \"" + zip + "\" \"" + installDirectory + "\" " + Environment.ProcessId,
            UseShellExecute = false
        });
        Environment.Exit(0);
    }
}

public static class InstallerHost
{
    public static void Install()
    {
        CrashLog.Trace("install");
        try
        {
            InstallCore();
        }
        catch (Exception ex)
        {
            var line = CrashLog.Fail("install", ex);
            MessageBox.Show(string.IsNullOrWhiteSpace(line) ? ex.Message : line, ProductInfo.Name);
        }
    }

    static void InstallCore()
    {
        var source = Environment.ProcessPath ?? throw new InvalidOperationException("The installer could not find itself.");
        if (!HashMatches(source))
        {
            var line = CrashLog.Fail("install", new InvalidOperationException("The installer hash did not match."));
            MessageBox.Show("The installer hash did not match. Flow Automatico was not installed. " + line, ProductInfo.Name);
            return;
        }

        Directory.CreateDirectory(AppPaths.AppDirectory);
        Directory.CreateDirectory(AppPaths.DataDirectory);
        var target = AppPaths.InstalledExe;
        if (!source.Equals(target, StringComparison.OrdinalIgnoreCase))
            File.Copy(source, target, true);
        var uninstall = Path.Combine(AppPaths.Root, "Uninstall.exe");
        if (!source.Equals(uninstall, StringComparison.OrdinalIgnoreCase))
            File.Copy(source, uninstall, true);

        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        Shortcut.Create(Path.Combine(programs, "Flow Automatico.lnk"), target, "");
        Shortcut.Create(Path.Combine(programs, "Uninstall Flow Automatico.lnk"), uninstall, "");
        try
        {
            new WindowsTriggerRegistrar().RegisterHost(target);
        }
        catch (Exception ex)
        {
            var line = CrashLog.Fail("install", ex);
            MessageBox.Show("Installed, but the sign-in trigger could not be registered. " + ex.Message + (string.IsNullOrWhiteSpace(line) ? "" : " " + line), ProductInfo.Name);
        }

        MessageBox.Show("Flow Automatico is installed for this Windows user. Your workflows stay on this PC. No administrator account was required.", ProductInfo.Name);
        Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
    }

    public static void Uninstall()
    {
        CrashLog.Trace("uninstall");
        try
        {
            new WindowsTriggerRegistrar().RemoveAll();
        }
        catch (Exception ex)
        {
            CrashLog.Fail("uninstall", ex);
        }

        try
        {
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            foreach (var name in new[] { "Flow Automatico.lnk", "Uninstall Flow Automatico.lnk" })
            {
                var link = Path.Combine(programs, name);
                if (File.Exists(link))
                    File.Delete(link);
            }

            InstallLayout.RemoveProgramFiles(AppPaths.Root);
        }
        catch (Exception ex)
        {
            var line = CrashLog.Fail("uninstall", ex);
            MessageBox.Show(string.IsNullOrWhiteSpace(line) ? ex.Message : line, ProductInfo.Name);
            return;
        }
        MessageBox.Show("Program files were removed. Your workflows, backups, credentials, and license were kept.", ProductInfo.Name);
        var self = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(self) && self.EndsWith("Uninstall.exe", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                Arguments = "/c timeout /t 2 > nul & del /f /q \"" + self + "\"",
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
    }

    static bool HashMatches(string source)
    {
        var hashFile = source + ".sha256";
        if (!File.Exists(hashFile))
            return true;
        var expected = File.ReadAllText(hashFile).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        var actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))).ToLowerInvariant();
        return actual.Equals(expected, StringComparison.OrdinalIgnoreCase);
    }
}

public static class Shortcut
{
    public static void Create(string path, string target, string arguments)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("Windows cannot create a Start menu shortcut.");
        dynamic shell = Activator.CreateInstance(type)
            ?? throw new InvalidOperationException("Windows cannot create a Start menu shortcut.");
        dynamic shortcut = shell.CreateShortcut(path);
        shortcut.TargetPath = target;
        shortcut.Arguments = arguments;
        shortcut.WorkingDirectory = Path.GetDirectoryName(target);
        shortcut.Save();
    }
}
