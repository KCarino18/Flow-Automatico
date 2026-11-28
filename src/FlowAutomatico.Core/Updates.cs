using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FlowAutomatico;

public sealed class UpdateManifest
{
    public string Product { get; set; } = "";
    public string Version { get; set; } = "";
    public string Platform { get; set; } = "";
    public string Channel { get; set; } = "stable";
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Notes { get; set; } = "";
}

public interface IUpdateTransport
{
    Task<byte[]?> GetAsync(Uri url, CancellationToken cancellationToken);
}

public interface IUpdateApplier
{
    void Apply(byte[] package, string installDirectory);
}

public sealed class UpdateCheckResult
{
    public string Status { get; init; } = "";
    public string Message { get; init; } = "";
    public bool ChangedFiles { get; init; }
}

public static class UpdateSignature
{
    public static byte[] Sign(byte[] payload, ECDsa privateKey) =>
        privateKey.SignData(payload, HashAlgorithmName.SHA256);

    public static bool Verify(byte[] payload, byte[] signature, ECDsa publicKey)
    {
        try
        {
            return publicKey.VerifyData(payload, signature, HashAlgorithmName.SHA256);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    public static ECDsa LoadPublic(string pem)
    {
        var key = ECDsa.Create();
        key.ImportFromPem(pem);
        return key;
    }
}

public static class VersionCompare
{
    public static int Compare(string left, string right)
    {
        var a = Parts(left);
        var b = Parts(right);
        for (var i = 0; i < 3; i++)
        {
            if (a[i] != b[i])
                return a[i].CompareTo(b[i]);
        }
        return 0;
    }

    static int[] Parts(string value)
    {
        var pieces = value.Split('.');
        var result = new int[3];
        for (var i = 0; i < 3; i++)
            result[i] = i < pieces.Length && int.TryParse(pieces[i], out var number) ? number : 0;
        return result;
    }
}

public sealed class UpdateService
{
    readonly IUpdateTransport _transport;
    readonly IUpdateApplier _applier;

    public UpdateService(IUpdateTransport transport, IUpdateApplier applier)
    {
        _transport = transport;
        _applier = applier;
    }

    public async Task<UpdateCheckResult> CheckAsync(
        string currentVersion,
        string installDirectory,
        bool allowApply,
        ECDsa publicKey,
        Uri manifestUri,
        Uri signatureUri,
        CancellationToken cancellationToken)
    {
        byte[]? manifestBytes;
        byte[]? signatureBytes;
        try
        {
            manifestBytes = await _transport.GetAsync(manifestUri, cancellationToken);
            signatureBytes = await _transport.GetAsync(signatureUri, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            return Offline("Couldn't confirm the latest version. This copy will keep running.");
        }

        if (manifestBytes == null || signatureBytes == null)
            return Offline("Couldn't confirm the latest version. This copy will keep running.");
        if (!UpdateSignature.Verify(manifestBytes, signatureBytes, publicKey))
            return Reject("The update manifest signature was rejected.");

        UpdateManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<UpdateManifest>(manifestBytes, JsonOptions.File);
        }
        catch (JsonException)
        {
            return Reject("The update manifest could not be read.");
        }
        if (manifest == null || manifest.Product != ProductInfo.Name || manifest.Platform != ProductInfo.Platform)
            return Reject("The update is for a different product or platform.");
        if (string.IsNullOrWhiteSpace(manifest.Version) || string.IsNullOrWhiteSpace(manifest.Sha256))
            return Reject("The update manifest is incomplete.");

        var comparison = VersionCompare.Compare(manifest.Version, currentVersion);
        if (comparison == 0)
            return new UpdateCheckResult { Status = "Current", Message = "Flow Automatico is up to date." };
        if (comparison < 0)
            return Reject("An older package was offered and was not installed.");
        if (!manifest.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return Reject("The update package URL was rejected.");
        if (!allowApply)
            return new UpdateCheckResult { Status = "Available", Message = "Version " + manifest.Version + " is available. This copy is not the installed folder, so it was not replaced." };

        byte[]? package;
        try
        {
            package = await _transport.GetAsync(new Uri(manifest.Url), cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            return new UpdateCheckResult { Status = "Failed", Message = "The update download stopped. The installed copy was left as it is." };
        }
        if (package == null)
            return new UpdateCheckResult { Status = "Failed", Message = "The update download stopped. The installed copy was left as it is." };

        var hash = Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant();
        if (!hash.Equals(manifest.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            return Reject("The update package hash did not match.");

        try
        {
            _applier.Apply(package, installDirectory);
        }
        catch (UpdateRollbackException ex)
        {
            return new UpdateCheckResult { Status = "RolledBack", Message = ex.Message };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return new UpdateCheckResult { Status = "Failed", Message = "The update could not be installed. The previous copy is still in place." };
        }

        return new UpdateCheckResult
        {
            Status = "Installed",
            ChangedFiles = true,
            Message = "Updated to " + manifest.Version + ". " + manifest.Notes
        };
    }

    static UpdateCheckResult Offline(string message) => new() { Status = "Offline", Message = message };
    static UpdateCheckResult Reject(string message) => new() { Status = "Rejected", Message = message };
}

public sealed class UpdateRollbackException : Exception
{
    public UpdateRollbackException(string message) : base(message) { }
}

public sealed class ZipUpdateApplier : IUpdateApplier
{
    readonly Func<string, bool> _probe;
    public ZipUpdateApplier(Func<string, bool>? probe = null) => _probe = probe ?? (_ => true);

    public void Apply(byte[] package, string installDirectory) =>
        UpdateInstaller.Apply(package, installDirectory, _probe);
}

public static class UpdateInstaller
{
    public static void Apply(byte[] package, string installDirectory, Func<string, bool> probeLaunch)
    {
        var parent = Directory.GetParent(installDirectory)?.FullName ?? Path.GetDirectoryName(installDirectory)!;
        var staging = Path.Combine(parent, "staging");
        var backup = Path.Combine(parent, "backup");
        if (Directory.Exists(staging))
            Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);
        var zipPath = Path.Combine(staging, "package.zip");
        File.WriteAllBytes(zipPath, package);
        ZipFile.ExtractToDirectory(zipPath, staging);
        File.Delete(zipPath);

        if (Directory.Exists(backup))
            Directory.Delete(backup, true);
        if (Directory.Exists(installDirectory))
            Directory.Move(installDirectory, backup);
        Directory.Move(staging, installDirectory);

        if (probeLaunch(installDirectory))
        {
            if (Directory.Exists(backup))
                Directory.Delete(backup, true);
            return;
        }

        if (Directory.Exists(installDirectory))
            Directory.Delete(installDirectory, true);
        if (Directory.Exists(backup))
            Directory.Move(backup, installDirectory);
        throw new UpdateRollbackException("The new version did not start. Flow Automatico restored the previous version.");
    }
}

public static class HttpUpdateTransportFactory
{
    public static IUpdateTransport Create() => new HttpUpdateTransport();

    sealed class HttpUpdateTransport : IUpdateTransport
    {
        public async Task<byte[]?> GetAsync(Uri url, CancellationToken cancellationToken)
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            using var response = await client.GetAsync(url, cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return null;
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }
    }
}

public interface ITriggerRegistrar
{
    void RegisterHost(string exePath);
    void RegisterSchedule(string workflowId, string timeOfDay, string exePath);
    void RemoveAll();
}

public sealed class MemoryTriggerRegistrar : ITriggerRegistrar
{
    public List<string> Calls { get; } = [];
    public void RegisterHost(string exePath) => Calls.Add("host " + exePath);
    public void RegisterSchedule(string workflowId, string timeOfDay, string exePath) => Calls.Add("schedule " + workflowId + " " + timeOfDay);
    public void RemoveAll() => Calls.Add("remove");
}

public static class TriggerSetup
{
    public static void Apply(DocumentStore store, ITriggerRegistrar registrar, string exePath)
    {
        registrar.RemoveAll();
        registrar.RegisterHost(exePath);
        foreach (var workflow in store.ListWorkflows())
        {
            if (!string.IsNullOrWhiteSpace(workflow.ScheduleTime))
                registrar.RegisterSchedule(workflow.Id, workflow.ScheduleTime, exePath);
        }
    }
}

public sealed class WindowsTriggerRegistrar : ITriggerRegistrar
{
    const string FolderName = "Flow Automatico";

    public void RegisterHost(string exePath) =>
        Register(FolderName + " Triggers", exePath, "--worker --host", logon: true, time: null);

    public void RegisterSchedule(string workflowId, string timeOfDay, string exePath) =>
        Register(FolderName + " " + workflowId, exePath, "--worker --schedule " + workflowId, logon: false, time: timeOfDay);

    public void RemoveAll()
    {
        dynamic? service = null;
        try
        {
            service = Connect();
            dynamic root = service.GetFolder("\\");
            try
            {
                dynamic folder = root.GetFolder("\\" + FolderName);
                dynamic tasks = folder.GetTasks(0);
                var names = new List<string>();
                foreach (dynamic task in tasks)
                    names.Add((string)task.Name);
                foreach (var name in names)
                    folder.DeleteTask(name, 0);
            }
            catch
            {
            }
        }
        finally
        {
            Release(service);
        }
    }

    static void Register(string name, string exePath, string arguments, bool logon, string? time)
    {
        dynamic? service = null;
        try
        {
            service = Connect();
            dynamic root = service.GetFolder("\\");
            dynamic folder;
            try
            {
                folder = root.GetFolder("\\" + FolderName);
            }
            catch
            {
                folder = root.CreateFolder(FolderName, "");
            }
            dynamic task = service.NewTask(0);
            task.RegistrationInfo.Description = "Flow Automatico local trigger";
            task.Principal.LogonType = 3;
            task.Principal.RunLevel = 0;
            task.Settings.Enabled = true;
            task.Settings.StartWhenAvailable = true;
            task.Settings.DisallowStartIfOnBatteries = false;
            task.Settings.StopIfGoingOnBatteries = false;
            if (logon)
            {
                dynamic trigger = task.Triggers.Create(9);
                trigger.Enabled = true;
            }
            else
            {
                if (!TimeSpan.TryParse(time, out var clock))
                    throw new InvalidOperationException("Use a schedule time like 09:00.");
                dynamic trigger = task.Triggers.Create(2);
                trigger.StartBoundary = DateTime.Today.Add(clock).ToString("yyyy-MM-ddTHH:mm:ss");
                trigger.DaysInterval = 1;
                trigger.Enabled = true;
            }
            dynamic action = task.Actions.Create(0);
            action.Path = exePath;
            action.Arguments = arguments;
            folder.RegisterTaskDefinition(name, task, 6, null, null, 3, null);
        }
        finally
        {
            Release(service);
        }
    }

    static dynamic Connect()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service")
            ?? throw new InvalidOperationException("Windows Task Scheduler is not available.");
        dynamic service = Activator.CreateInstance(type)
            ?? throw new InvalidOperationException("Windows Task Scheduler is not available.");
        service.Connect();
        return service;
    }

    static void Release(dynamic? service)
    {
        if (service == null)
            return;
        try
        {
            Marshal.FinalReleaseComObject(service);
        }
        catch (InvalidCastException)
        {
        }
    }
}
