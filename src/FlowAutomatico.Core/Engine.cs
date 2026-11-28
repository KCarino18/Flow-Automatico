namespace FlowAutomatico;

public interface IWorkflowFiles
{
    bool Exists(string fullPath);
    byte[] Read(string fullPath);
    IReadOnlyList<string> List(string fullPath);
    void Write(string fullPath, byte[] data);
    void Copy(string from, string to, bool overwrite);
    void Move(string from, string to);
    void Delete(string fullPath);
    void CreateBackup(string fullPath, string undoToken);
    bool Restore(string undoToken);
}

public sealed class PathRejectedException : Exception
{
    public PathRejectedException(string message) : base(message) { }
}

public sealed class DiskWorkflowFiles : IWorkflowFiles
{
    readonly string _backupRoot;
    public DiskWorkflowFiles(string backupRoot) => _backupRoot = backupRoot;

    public bool Exists(string fullPath) => File.Exists(fullPath) || Directory.Exists(fullPath);
    public byte[] Read(string fullPath) => File.ReadAllBytes(fullPath);
    public IReadOnlyList<string> List(string fullPath) =>
        Directory.Exists(fullPath) ? Directory.EnumerateFileSystemEntries(fullPath).ToList() : [];

    public void Write(string fullPath, byte[] data)
    {
        var parent = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);
        var temporary = fullPath + ".writing";
        File.WriteAllBytes(temporary, data);
        if (File.Exists(fullPath))
            File.Replace(temporary, fullPath, null);
        else
            File.Move(temporary, fullPath);
    }

    public void Copy(string from, string to, bool overwrite)
    {
        var parent = Path.GetDirectoryName(to);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);
        File.Copy(from, to, overwrite);
    }

    public void Move(string from, string to)
    {
        var parent = Path.GetDirectoryName(to);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);
        if (File.Exists(to))
            File.Delete(to);
        File.Move(from, to);
    }

    public void Delete(string fullPath)
    {
        if (File.Exists(fullPath))
            File.Delete(fullPath);
    }

    public void CreateBackup(string fullPath, string undoToken)
    {
        var dir = Path.Combine(_backupRoot, undoToken);
        Directory.CreateDirectory(dir);
        AtomicFile.Write(Path.Combine(dir, "meta.json"), System.Text.Json.JsonSerializer.Serialize(new BackupMeta { Path = fullPath }, JsonOptions.File));
        if (File.Exists(fullPath))
            File.Copy(fullPath, Path.Combine(dir, "original.bin"), true);
        else
            File.WriteAllText(Path.Combine(dir, "missing.txt"), "missing");
    }

    public bool Restore(string undoToken)
    {
        var dir = Path.Combine(_backupRoot, undoToken);
        var metaPath = Path.Combine(dir, "meta.json");
        if (!File.Exists(metaPath))
            return false;
        var meta = System.Text.Json.JsonSerializer.Deserialize<BackupMeta>(File.ReadAllText(metaPath), JsonOptions.File);
        if (meta == null || string.IsNullOrWhiteSpace(meta.Path))
            return false;
        var bin = Path.Combine(dir, "original.bin");
        if (File.Exists(Path.Combine(dir, "missing.txt")) && !File.Exists(bin))
        {
            if (File.Exists(meta.Path))
                File.Delete(meta.Path);
            return true;
        }
        if (!File.Exists(bin))
            return false;
        var parent = Path.GetDirectoryName(meta.Path);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);
        File.Copy(bin, meta.Path, true);
        return true;
    }

    sealed class BackupMeta
    {
        public string Path { get; set; } = "";
    }
}

public sealed class WorkflowEngine
{
    readonly DocumentStore _store;
    readonly IWorkflowFiles _files;
    readonly IAiClient _ai;
    readonly IReadOnlyList<string> _secrets;

    public WorkflowEngine(DocumentStore store, IWorkflowFiles files, IAiClient ai, IReadOnlyList<string>? secrets = null)
    {
        _store = store;
        _files = files;
        _ai = ai;
        _secrets = secrets ?? [];
    }

    public async Task<RunOutcome> ExecuteAsync(WorkflowDocument workflow, RunDocument run, CancellationToken cancellationToken)
    {
        var errors = GraphValidator.Validate(workflow);
        if (errors.Count > 0)
            return Fail(run, string.Join(" ", errors));

        var staticPathError = ValidateStaticPaths(workflow);
        if (staticPathError != null)
            return Fail(run, staticPathError);

        run.Status = RunStatus.Running;
        run.Error = null;
        _store.SaveRun(run);
        CrashLog.SetSecrets(_secrets);
        CrashLog.SetContext(workflow.Id, run.Id, null);
        if (run.DryRun)
            CrashLog.Trace("dry-run", _store.Root);

        var entryType = NodeTypes.ForStartMode(run.StartMode);
        var queue = new Queue<string>(workflow.Nodes.Where(n => n.Type == entryType).Select(n => n.Id));
        if (queue.Count == 0)
            return Fail(run, "This run has no matching start step.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_store.IsCancelRequested(run.Id))
                return Cancel(run);

            var id = queue.Dequeue();
            if (!seen.Add(id))
                continue;
            var node = workflow.Nodes.FirstOrDefault(n => n.Id == id);
            if (node == null)
                return Fail(run, "The workflow points at a missing step.");

            if (run.CompletedNodeIds.Contains(id, StringComparer.Ordinal))
            {
                foreach (var next in Successors(workflow, node, run))
                    queue.Enqueue(next);
                continue;
            }

            CrashLog.SetContext(workflow.Id, run.Id, node.Id);
            if (node.Type is NodeTypes.ListFolder or NodeTypes.ReadFile or NodeTypes.CopyFile or NodeTypes.MoveFile or NodeTypes.WriteFile or NodeTypes.DeleteFile)
                CrashLog.Trace("file action", _store.Root);

            StepResult step;
            try
            {
                step = await ExecuteNodeAsync(workflow, run, node, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return Cancel(run);
            }
            catch (PathRejectedException ex)
            {
                return FailStep(run, "file action", ex, ex.Message);
            }
            catch (IOException ex)
            {
                return FailStep(run, "file action", ex, "The disk rejected a file change: " + Redaction.Redact(ex.Message, _secrets));
            }
            catch (AiException ex)
            {
                return FailStep(run, "provider call", ex, ProviderMessage(ex));
            }

            if (step.Kind == StepKind.Wait)
            {
                run.Status = RunStatus.WaitingForApproval;
                run.WaitingNodeId = node.Id;
                run.PendingSummary = step.Summary;
                _store.SaveRun(run);
                return new RunOutcome { Status = run.Status, WaitingNodeId = node.Id, Message = step.Summary };
            }

            if (step.Kind == StepKind.Cancel)
                return Cancel(run);

            run.CompletedNodeIds.Add(node.Id);
            run.WaitingNodeId = null;
            run.PendingSummary = null;
            _store.SaveRun(run);
            foreach (var next in Successors(workflow, node, run))
                queue.Enqueue(next);
        }

        run.Status = run.DryRun ? RunStatus.DryRunCompleted : RunStatus.Completed;
        run.FinishedAt = DateTimeOffset.Now;
        _store.SaveRun(run);
        return new RunOutcome { Status = run.Status, Message = run.Status };
    }

    static string? ValidateStaticPaths(WorkflowDocument workflow)
    {
        foreach (var root in workflow.AllowedRoots)
        {
            if (!PathSandbox.TryResolve(root, [root], out _, out var error))
                return error;
        }

        foreach (var node in workflow.Nodes)
        {
            foreach (var key in new[] { "path", "from", "to" })
            {
                if (!node.Config.TryGetValue(key, out var value) || value.Contains("{{", StringComparison.Ordinal))
                    continue;
                if (string.IsNullOrWhiteSpace(value))
                    continue;
                if (!PathSandbox.TryResolve(value, workflow.AllowedRoots, out _, out var error))
                    return error;
            }
        }
        return null;
    }

    async Task<StepResult> ExecuteNodeAsync(WorkflowDocument workflow, RunDocument run, NodeRecord node, CancellationToken cancellationToken)
    {
        switch (node.Type)
        {
            case NodeTypes.ManualStart:
            case NodeTypes.FolderTrigger:
            case NodeTypes.ScheduleTrigger:
                if (run.Inputs.TryGetValue("path", out var triggerPath))
                    run.Variables["TriggerPath"] = triggerPath;
                return StepResult.Done();
            case NodeTypes.SetVariable:
                run.Variables[node.ConfigValue("name", "value")] = Templates.Apply(node.ConfigValue("value"), run);
                return StepResult.Done();
            case NodeTypes.Compare:
            case NodeTypes.Branch:
                run.Variables["$flag:" + node.Id] = Compare(node, run) ? "true" : "false";
                return StepResult.Done();
            case NodeTypes.Approval:
                if (run.DryRun)
                {
                    Log(run, node, "dry-run", "approval", "would wait for approval", null);
                    return StepResult.Done();
                }
                if (!_store.HasTrustedApproval(run.Id, node.Id))
                    return StepResult.Wait("Approve this step before the workflow continues.");
                return StepResult.Done();
            case NodeTypes.ListFolder:
                return ListFolder(workflow, run, node);
            case NodeTypes.ReadFile:
                return ReadFile(workflow, run, node);
            case NodeTypes.WriteFile:
                return WriteFile(workflow, run, node);
            case NodeTypes.CopyFile:
                return CopyFile(workflow, run, node);
            case NodeTypes.MoveFile:
                return MoveFile(workflow, run, node);
            case NodeTypes.DeleteFile:
                return DeleteFile(workflow, run, node);
            case NodeTypes.AiExtract:
                return await ExtractAsync(workflow, run, node, cancellationToken).ConfigureAwait(false);
            default:
                throw new PathRejectedException("Node type '" + node.Type + "' is not allowed.");
        }
    }

    StepResult ListFolder(WorkflowDocument workflow, RunDocument run, NodeRecord node)
    {
        var full = Require(Templates.Apply(node.ConfigValue("path"), run), workflow);
        var names = _files.List(full);
        run.Variables[node.ConfigValue("variable", "files")] = string.Join(Environment.NewLine, names);
        Log(run, node, "list", full, names.Count + " entries", null);
        return StepResult.Done();
    }

    StepResult ReadFile(WorkflowDocument workflow, RunDocument run, NodeRecord node)
    {
        var full = Require(Templates.Apply(node.ConfigValue("path"), run), workflow);
        if (!_files.Exists(full))
            throw new PathRejectedException("File does not exist: " + full);
        var text = System.Text.Encoding.UTF8.GetString(_files.Read(full));
        run.Variables[node.ConfigValue("variable", "text")] = text;
        Log(run, node, "read", full, text.Length + " characters", null);
        return StepResult.Done();
    }

    StepResult WriteFile(WorkflowDocument workflow, RunDocument run, NodeRecord node)
    {
        var full = Require(Templates.Apply(node.ConfigValue("path"), run), workflow);
        var content = Templates.Apply(node.ConfigValue("content"), run);
        var exists = _files.Exists(full);
        if (run.DryRun)
        {
            Log(run, node, "dry-run", full, exists ? "would overwrite" : "would create", null);
            return StepResult.Done();
        }
        if (exists && !_store.HasTrustedApproval(run.Id, node.Id))
            return StepResult.Wait("Overwrite " + full + "?");
        string? token = null;
        if (exists)
        {
            token = NewToken();
            _files.CreateBackup(full, token);
        }
        _files.Write(full, System.Text.Encoding.UTF8.GetBytes(content));
        Log(run, node, "write", full, "wrote " + content.Length + " characters", token);
        return StepResult.Done();
    }

    StepResult CopyFile(WorkflowDocument workflow, RunDocument run, NodeRecord node)
    {
        var from = Require(Templates.Apply(node.ConfigValue("from"), run), workflow);
        var to = Require(Templates.Apply(node.ConfigValue("to"), run), workflow);
        var exists = _files.Exists(to);
        if (run.DryRun)
        {
            Log(run, node, "dry-run", from, "would copy to " + to, null);
            return StepResult.Done();
        }
        if (exists && !_store.HasTrustedApproval(run.Id, node.Id))
            return StepResult.Wait("Copy over " + to + "?");
        string? token = null;
        if (exists)
        {
            token = NewToken();
            _files.CreateBackup(to, token);
        }
        _files.Copy(from, to, true);
        Log(run, node, "copy", from, to, token);
        return StepResult.Done();
    }

    StepResult MoveFile(WorkflowDocument workflow, RunDocument run, NodeRecord node)
    {
        var from = Require(Templates.Apply(node.ConfigValue("from"), run), workflow);
        var to = Require(Templates.Apply(node.ConfigValue("to"), run), workflow);
        if (run.DryRun)
        {
            Log(run, node, "dry-run", from, "would move to " + to, null);
            return StepResult.Done();
        }
        if (!_store.HasTrustedApproval(run.Id, node.Id))
            return StepResult.Wait("Move " + from + " to " + to + "?");
        var token = NewToken();
        _files.CreateBackup(from, token);
        _files.Move(from, to);
        Log(run, node, "move", from, to, token);
        return StepResult.Done();
    }

    StepResult DeleteFile(WorkflowDocument workflow, RunDocument run, NodeRecord node)
    {
        var full = Require(Templates.Apply(node.ConfigValue("path"), run), workflow);
        if (run.DryRun)
        {
            Log(run, node, "dry-run", full, "would delete", null);
            return StepResult.Done();
        }
        if (!_store.HasTrustedApproval(run.Id, node.Id))
            return StepResult.Wait("Delete " + full + "?");
        var token = NewToken();
        _files.CreateBackup(full, token);
        _files.Delete(full);
        Log(run, node, "delete", full, "deleted", token);
        return StepResult.Done();
    }

    async Task<StepResult> ExtractAsync(WorkflowDocument workflow, RunDocument run, NodeRecord node, CancellationToken cancellationToken)
    {
        var settings = _store.LoadSettings();
        var input = Templates.Apply(node.ConfigValue("input"), run);
        if (string.IsNullOrWhiteSpace(input) && run.Variables.TryGetValue(node.ConfigValue("inputVariable", "text"), out var variable))
            input = variable;
        var prompt = Templates.Apply(node.ConfigValue("prompt", "Extract the requested fields."), run) + "\n\n" + input;
        var provider = node.ConfigValue("provider", settings.Provider);
        var model = node.ConfigValue("model", settings.Model);
        if (run.DryRun)
        {
            Log(run, node, "dry-run", provider, "would send " + prompt.Length + " characters", null);
            return StepResult.Done();
        }
        if (!_store.HasTrustedApproval(run.Id, node.Id))
            return StepResult.Wait("Send " + prompt.Length + " characters to " + provider + " (" + model + ")? Estimated " + CostEstimate.Usd(provider, prompt.Length).ToString("0.000") + " USD.");

        var result = await _ai.GenerateAsync(new GenerateRequest
        {
            Provider = provider,
            Model = model,
            Messages = [new AiMessage { Role = "user", Content = prompt }],
            SchemaJson = node.Config.TryGetValue("schema", out var schema) ? schema : null,
            BudgetUsd = settings.BudgetUsd,
            TimeoutSeconds = settings.TimeoutSeconds,
            MaxRetries = settings.MaxRetries,
            OllamaBase = settings.OllamaBase,
            LmStudioBase = settings.LmStudioBase
        }, cancellationToken).ConfigureAwait(false);
        run.Variables[node.ConfigValue("variable", "extract")] = result.Text;
        Log(run, node, "ai-extract", provider, Redaction.Redact(result.Text, _secrets), null);
        return StepResult.Done();
    }

    static bool Compare(NodeRecord node, RunDocument run)
    {
        var left = Templates.Apply(node.ConfigValue("left"), run);
        var right = Templates.Apply(node.ConfigValue("right"), run);
        var op = node.ConfigValue("op", "eq");
        if (decimal.TryParse(left, out var leftNumber) && decimal.TryParse(right, out var rightNumber))
        {
            return op switch
            {
                "gt" => leftNumber > rightNumber,
                "lt" => leftNumber < rightNumber,
                "neq" => leftNumber != rightNumber,
                "contains" => left.Contains(right, StringComparison.OrdinalIgnoreCase),
                _ => leftNumber == rightNumber
            };
        }
        return op switch
        {
            "neq" => !string.Equals(left, right, StringComparison.OrdinalIgnoreCase),
            "contains" => left.Contains(right, StringComparison.OrdinalIgnoreCase),
            "gt" => string.Compare(left, right, StringComparison.OrdinalIgnoreCase) > 0,
            "lt" => string.Compare(left, right, StringComparison.OrdinalIgnoreCase) < 0,
            _ => string.Equals(left, right, StringComparison.OrdinalIgnoreCase)
        };
    }

    static IEnumerable<string> Successors(WorkflowDocument workflow, NodeRecord node, RunDocument run)
    {
        run.Variables.TryGetValue("$flag:" + node.Id, out var flag);
        foreach (var edge in workflow.Edges.Where(e => e.Source == node.Id).OrderBy(e => e.Id, StringComparer.Ordinal))
        {
            if (edge.When is "always" or "")
            {
                yield return edge.Target;
                continue;
            }
            if (flag != null && edge.When == flag)
                yield return edge.Target;
        }
    }

    string Require(string path, WorkflowDocument workflow)
    {
        if (!PathSandbox.TryResolve(path, workflow.AllowedRoots, out var full, out var error))
            throw new PathRejectedException(error ?? "Path is invalid.");
        return full;
    }

    void Log(RunDocument run, NodeRecord node, string action, string? before, string? after, string? undoToken)
    {
        _store.SaveAction(new ActionLogDocument
        {
            RunId = run.Id,
            NodeId = node.Id,
            Action = action,
            Before = Redaction.Redact(before, _secrets),
            After = Redaction.Redact(after, _secrets),
            UndoToken = undoToken
        });
    }

    RunOutcome FailStep(RunDocument run, string operation, Exception exception, string message)
    {
        CrashLog.Fail(operation, exception, _store.Root);
        return Fail(run, message);
    }

    static string ProviderMessage(AiException exception) => exception switch
    {
        AiAuthenticationException => "The AI provider rejected the credential.",
        AiRateLimitException => "The AI provider rate limit was reached.",
        AiNetworkException => "The AI provider could not be reached. The finished steps were kept so you can resume.",
        AiMalformedException => "The AI provider returned a response this step could not use.",
        _ => exception.Message
    };

    RunOutcome Fail(RunDocument run, string message)
    {
        run.Status = RunStatus.Failed;
        run.Error = Redaction.Redact(message, _secrets);
        run.FinishedAt = DateTimeOffset.Now;
        _store.SaveRun(run);
        DiagnosticLog.Append(_store.Root, run.Error, _secrets);
        return new RunOutcome { Status = run.Status, Message = run.Error };
    }

    RunOutcome Cancel(RunDocument run)
    {
        run.Status = RunStatus.Cancelled;
        run.Error = "Cancelled.";
        run.FinishedAt = DateTimeOffset.Now;
        _store.SaveRun(run);
        return new RunOutcome { Status = run.Status, Message = run.Error };
    }

    static string NewToken() => Guid.NewGuid().ToString("n");

    public bool UndoLatest(string? workflowId = null)
    {
        HashSet<string>? runIds = null;
        if (!string.IsNullOrWhiteSpace(workflowId))
            runIds = _store.ListRuns().Where(run => run.WorkflowId == workflowId).Select(run => run.Id).ToHashSet(StringComparer.Ordinal);
        var action = _store.ListActions()
            .Where(item => !item.Undone && !string.IsNullOrWhiteSpace(item.UndoToken))
            .Where(item => runIds == null || runIds.Contains(item.RunId))
            .OrderBy(item => item.At)
            .LastOrDefault();
        if (action?.UndoToken == null)
            return false;
        if (!_files.Restore(action.UndoToken))
            return false;
        if (action.Action == "move" && !string.IsNullOrWhiteSpace(action.After) && File.Exists(action.After))
            File.Delete(action.After);
        action.Undone = true;
        _store.SaveAction(action);
        return true;
    }
}

enum StepKind { Done, Wait, Cancel }

sealed class StepResult
{
    public StepKind Kind { get; init; }
    public string? Summary { get; init; }
    public static StepResult Done() => new() { Kind = StepKind.Done };
    public static StepResult Wait(string summary) => new() { Kind = StepKind.Wait, Summary = summary };
    public static StepResult FailResult(string summary) => throw new InvalidOperationException(summary);
}

public sealed class TriggerCoordinator
{
    readonly DocumentStore _store;
    public TriggerCoordinator(DocumentStore store) => _store = store;

    public string Submit(RunDocument run, Func<RunDocument, string> execute)
    {
        _store.SaveRun(run);
        _store.Enqueue(run.WorkflowId, run.Id);
        Pump(run.WorkflowId, execute);
        return _store.LoadRun(run.Id)?.Status ?? RunStatus.Queued;
    }

    public void Pump(string workflowId, Func<RunDocument, string> execute)
    {
        while (true)
        {
            var gate = WorkflowLock.TryAcquire(_store.Root, workflowId);
            if (gate == null)
                return;
            try
            {
                while (_store.Dequeue(workflowId) is string runId)
                {
                    var run = _store.LoadRun(runId);
                    if (run == null || run.Status is RunStatus.Completed or RunStatus.Cancelled or RunStatus.DryRunCompleted)
                        continue;
                    execute(run);
                }
            }
            finally
            {
                gate.Dispose();
            }
            if (!_store.HasQueued(workflowId))
                return;
        }
    }
}

public static class FolderEvents
{
    public static bool ShouldStart(WorkflowDocument workflow, string fullPath)
    {
        if (string.IsNullOrWhiteSpace(workflow.FolderTriggerPath))
            return false;
        return PathSandbox.TryResolve(fullPath, workflow.AllowedRoots, out var resolved, out _)
            && PathSandbox.TryResolve(workflow.FolderTriggerPath, workflow.AllowedRoots, out var folder, out _)
            && (resolved.Equals(folder, StringComparison.OrdinalIgnoreCase)
                || resolved.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    public static bool Accepts(WatcherChangeTypes change, WorkflowDocument workflow, string fullPath) =>
        change == WatcherChangeTypes.Created && ShouldStart(workflow, fullPath);
}

public static class InstallLayout
{
    public static void RemoveProgramFiles(string root)
    {
        foreach (var name in new[] { "app", "staging", "backup" })
        {
            var path = Path.Combine(root, name);
            if (Directory.Exists(path))
                Directory.Delete(path, true);
        }
    }
}
