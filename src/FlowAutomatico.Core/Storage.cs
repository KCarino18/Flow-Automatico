namespace FlowAutomatico;

public static class AtomicFile
{
    public static void Write(string path, string contents)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var temporary = path + "." + Guid.NewGuid().ToString("n") + ".tmp";
        File.WriteAllText(temporary, contents);
        if (File.Exists(path))
            File.Replace(temporary, path, null);
        else
        {
            try
            {
                File.Move(temporary, path);
            }
            catch (IOException) when (File.Exists(path))
            {
                File.Replace(temporary, path, null);
            }
        }
    }
}

public static class Migrations
{
    public const int Current = 1;

    public static void Apply(string root)
    {
        Directory.CreateDirectory(root);
        if (ReadVersion(root) >= Current)
            return;

        var staging = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + ".migration";
        var backup = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + ".bak";
        if (Directory.Exists(staging))
            Directory.Delete(staging, true);
        CopyDirectory(root, staging);
        foreach (var file in Directory.EnumerateFiles(staging, "*.json", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "journal" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                var text = File.ReadAllText(file);
                if (!text.Contains("\"schemaVersion\"", StringComparison.OrdinalIgnoreCase)
                    && text.Contains("\"nodes\"", StringComparison.OrdinalIgnoreCase))
                {
                    text = text.TrimEnd();
                    if (text.EndsWith('}'))
                        text = text[..^1] + ",\n  \"schemaVersion\": 1\n}";
                    File.WriteAllText(file, text);
                }
            }
            catch (IOException ex)
            {
                CrashLog.Fail("store migration", ex, root);
            }
        }

        AtomicFile.Write(Path.Combine(staging, "schema.version"), Current.ToString());
        if (Directory.Exists(backup))
            Directory.Delete(backup, true);
        Directory.Move(root, backup);
        Directory.Move(staging, root);
        Directory.Delete(backup, true);
    }

    public static int ReadVersion(string root)
    {
        var path = Path.Combine(root, "schema.version");
        if (!File.Exists(path))
            return 0;
        return int.TryParse(File.ReadAllText(path).Trim(), out var version) ? version : 0;
    }

    static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                continue;
            File.Copy(file, Path.Combine(destination, name), true);
        }
        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(directory);
            if (name.EndsWith(".migration", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                continue;
            CopyDirectory(directory, Path.Combine(destination, name));
        }
    }
}

public sealed class DocumentStore
{
    public string Root { get; }

    public DocumentStore(string root)
    {
        Root = root;
        Migrations.Apply(root);
        Directory.CreateDirectory(Path.Combine(root, "workflows"));
        Directory.CreateDirectory(Path.Combine(root, "runs"));
        Directory.CreateDirectory(Path.Combine(root, "journal"));
        Directory.CreateDirectory(Path.Combine(root, "approvals"));
        Directory.CreateDirectory(Path.Combine(root, "locks"));
        Directory.CreateDirectory(Path.Combine(root, "queues"));
        Directory.CreateDirectory(Path.Combine(root, "backups"));
        Directory.CreateDirectory(Path.Combine(root, "cancel"));
    }

    public void SaveWorkflow(WorkflowDocument workflow)
    {
        workflow.SchemaVersion = Migrations.Current;
        AtomicFile.Write(WorkflowPath(workflow.Id), System.Text.Json.JsonSerializer.Serialize(workflow, JsonOptions.File));
    }

    public WorkflowDocument? LoadWorkflow(string id)
    {
        var path = WorkflowPath(id);
        return File.Exists(path)
            ? System.Text.Json.JsonSerializer.Deserialize<WorkflowDocument>(File.ReadAllText(path), JsonOptions.File)
            : null;
    }

    public IReadOnlyList<WorkflowDocument> ListWorkflows()
    {
        var list = new List<WorkflowDocument>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root, "workflows"), "*.json"))
        {
            try
            {
                var workflow = System.Text.Json.JsonSerializer.Deserialize<WorkflowDocument>(File.ReadAllText(file), JsonOptions.File);
                if (workflow != null)
                    list.Add(workflow);
            }
            catch (System.Text.Json.JsonException)
            {
                DiagnosticLog.Append(Root, "Skipped an unreadable workflow file.", null);
            }
        }
        return list.OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void SaveRun(RunDocument run) =>
        AtomicFile.Write(RunPath(run.Id), System.Text.Json.JsonSerializer.Serialize(run, JsonOptions.File));

    public RunDocument? LoadRun(string id)
    {
        var path = RunPath(id);
        return File.Exists(path)
            ? System.Text.Json.JsonSerializer.Deserialize<RunDocument>(File.ReadAllText(path), JsonOptions.File)
            : null;
    }

    public IReadOnlyList<RunDocument> ListRuns()
    {
        var list = new List<RunDocument>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root, "runs"), "*.json"))
        {
            try
            {
                var run = System.Text.Json.JsonSerializer.Deserialize<RunDocument>(File.ReadAllText(file), JsonOptions.File);
                if (run != null)
                    list.Add(run);
            }
            catch (System.Text.Json.JsonException)
            {
                DiagnosticLog.Append(Root, "Skipped an unreadable run file.", null);
            }
        }
        return list.OrderByDescending(r => r.StartedAt).ToList();
    }

    public void SaveAction(ActionLogDocument log) =>
        AtomicFile.Write(Path.Combine(Root, "journal", log.Id + ".json"), System.Text.Json.JsonSerializer.Serialize(log, JsonOptions.File));

    public IReadOnlyList<ActionLogDocument> ListActions(string? runId = null)
    {
        var list = new List<ActionLogDocument>();
        var folder = Path.Combine(Root, "journal");
        if (!Directory.Exists(folder))
            return list;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                var log = System.Text.Json.JsonSerializer.Deserialize<ActionLogDocument>(File.ReadAllText(file), JsonOptions.File);
                if (log != null && (runId == null || log.RunId == runId))
                    list.Add(log);
            }
            catch (System.Text.Json.JsonException)
            {
            }
        }
        return list.OrderBy(a => a.At).ToList();
    }

    public void SaveApproval(ApprovalRecord approval)
    {
        if (!string.Equals(approval.Source, "review-screen", StringComparison.Ordinal) || !approval.Granted)
            throw new InvalidOperationException("Approvals can only be recorded from the review screen.");
        AtomicFile.Write(ApprovalPath(approval.RunId, approval.NodeId), System.Text.Json.JsonSerializer.Serialize(approval, JsonOptions.File));
    }

    public ApprovalRecord? LoadApproval(string runId, string nodeId)
    {
        var path = ApprovalPath(runId, nodeId);
        if (!File.Exists(path))
            return null;
        return System.Text.Json.JsonSerializer.Deserialize<ApprovalRecord>(File.ReadAllText(path), JsonOptions.File);
    }

    public bool HasTrustedApproval(string runId, string nodeId)
    {
        var approval = LoadApproval(runId, nodeId);
        return approval is { Granted: true, Source: "review-screen" };
    }

    public SettingsDocument LoadSettings()
    {
        var path = Path.Combine(Root, "settings.json");
        if (!File.Exists(path))
            return new SettingsDocument();
        return System.Text.Json.JsonSerializer.Deserialize<SettingsDocument>(File.ReadAllText(path), JsonOptions.File) ?? new SettingsDocument();
    }

    public void SaveSettings(SettingsDocument settings) =>
        AtomicFile.Write(Path.Combine(Root, "settings.json"), System.Text.Json.JsonSerializer.Serialize(settings, JsonOptions.File));

    public void Enqueue(string workflowId, string runId)
    {
        WithQueue(workflowId, items =>
        {
            if (!items.Contains(runId, StringComparer.Ordinal))
                items.Add(runId);
        });
    }

    public string? Dequeue(string workflowId)
    {
        string? next = null;
        WithQueue(workflowId, items =>
        {
            if (items.Count == 0)
                return;
            next = items[0];
            items.RemoveAt(0);
        });
        return next;
    }

    void WithQueue(string workflowId, Action<List<string>> change)
    {
        var lockPath = Path.Combine(Root, "locks", workflowId + ".queue.lock");
        Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
        for (var attempt = 0; attempt < 40; attempt++)
        {
            try
            {
                using var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                var items = ReadQueue(workflowId);
                change(items);
                AtomicFile.Write(QueuePath(workflowId), System.Text.Json.JsonSerializer.Serialize(items, JsonOptions.File));
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(15);
            }
        }
        throw new IOException("The workflow queue is busy.");
    }

    public bool HasQueued(string workflowId) => ReadQueue(workflowId).Count > 0;

    public void RequestCancel(string runId) =>
        AtomicFile.Write(Path.Combine(Root, "cancel", runId + ".cancel"), "cancel");

    public bool IsCancelRequested(string runId) =>
        File.Exists(Path.Combine(Root, "cancel", runId + ".cancel"));

    List<string> ReadQueue(string workflowId)
    {
        var path = QueuePath(workflowId);
        if (!File.Exists(path))
            return [];
        return System.Text.Json.JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path), JsonOptions.File) ?? [];
    }

    string WorkflowPath(string id) => Path.Combine(Root, "workflows", id + ".json");
    string RunPath(string id) => Path.Combine(Root, "runs", id + ".json");
    string QueuePath(string id) => Path.Combine(Root, "queues", id + ".json");
    string ApprovalPath(string runId, string nodeId) => Path.Combine(Root, "approvals", runId + "_" + nodeId + ".json");
}

public sealed class WorkflowLock : IDisposable
{
    readonly FileStream _stream;
    WorkflowLock(FileStream stream) => _stream = stream;

    public static WorkflowLock? TryAcquire(string root, string workflowId)
    {
        var path = Path.Combine(root, "locks", workflowId + ".lock");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return new WorkflowLock(stream);
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void Dispose() => _stream.Dispose();
}
