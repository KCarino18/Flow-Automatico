namespace FlowAutomatico;

public static class ProductInfo
{
    public const string Name = "Flow Automatico";
    public const string Subtitle = "AI Desktop Automation Studio";
    public const string Version = "1.0.0";
    public const string Platform = "win-x64";
    public const string Headline = "Describe a workflow. Run it on your own PC.";
    public const string RepoOwner = "KCarino18";
    public const string RepoName = "Flow-Automatico";
    public const string GumroadProductId = "flow-automatico";
    public const string ManifestUrl = "https://raw.githubusercontent.com/KCarino18/Flow-Automatico/main/updates/win-x64/manifest.json";
    public const string ManifestSignatureUrl = "https://raw.githubusercontent.com/KCarino18/Flow-Automatico/main/updates/win-x64/manifest.sig";

    public const string PinnedPublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEXrkcU2U34R49nlwySXUkthXKmpjd
        Fvrd/aWlwViH8xZZ2DVPfSW56hozOVMArZYQKdGaB44QtShufQ220DBs8Q==
        -----END PUBLIC KEY-----
        """;

    public static readonly string[] AllowedNodeTypes =
    [
        NodeTypes.ManualStart,
        NodeTypes.FolderTrigger,
        NodeTypes.ScheduleTrigger,
        NodeTypes.ListFolder,
        NodeTypes.ReadFile,
        NodeTypes.CopyFile,
        NodeTypes.MoveFile,
        NodeTypes.WriteFile,
        NodeTypes.DeleteFile,
        NodeTypes.SetVariable,
        NodeTypes.Compare,
        NodeTypes.Branch,
        NodeTypes.AiExtract,
        NodeTypes.Approval
    ];
}

public static class NodeTypes
{
    public const string ManualStart = "manual-start";
    public const string FolderTrigger = "folder-trigger";
    public const string ScheduleTrigger = "schedule-trigger";
    public const string ListFolder = "list-folder";
    public const string ReadFile = "read-file";
    public const string CopyFile = "copy-file";
    public const string MoveFile = "move-file";
    public const string WriteFile = "write-file";
    public const string DeleteFile = "delete-file";
    public const string SetVariable = "set-variable";
    public const string Compare = "compare";
    public const string Branch = "branch";
    public const string AiExtract = "ai-extract";
    public const string Approval = "approval";

    public static bool IsEntry(string type) =>
        type is ManualStart or FolderTrigger or ScheduleTrigger;

    public static string ForStartMode(string startMode) => startMode switch
    {
        "folder" => FolderTrigger,
        "schedule" => ScheduleTrigger,
        _ => ManualStart
    };
}

public static class RunStatus
{
    public const string Pending = "Pending";
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string WaitingForApproval = "WaitingForApproval";
    public const string Completed = "Completed";
    public const string DryRunCompleted = "DryRunCompleted";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
}

public static class AppPaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ProductInfo.Name);

    public static string AppDirectory => Path.Combine(Root, "app");
    public static string DataDirectory => Path.Combine(Root, "data");
    public static string LicenseFile => Path.Combine(Root, "license.dat");
    public static string InstalledExe => Path.Combine(AppDirectory, "FlowAutomatico.exe");

    public static bool IsInstalledCopy(string? processPath)
    {
        if (string.IsNullOrWhiteSpace(processPath))
            return false;
        var dir = Path.GetDirectoryName(Path.GetFullPath(processPath));
        return dir != null && dir.Equals(Path.GetFullPath(AppDirectory), StringComparison.OrdinalIgnoreCase);
    }
}
