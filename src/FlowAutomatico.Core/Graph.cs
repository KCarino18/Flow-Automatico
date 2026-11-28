using System.Text.RegularExpressions;

namespace FlowAutomatico;

public static class GraphValidator
{
    public static IReadOnlyList<string> Validate(WorkflowDocument workflow)
    {
        var errors = new List<string>();
        if (workflow.Nodes.Count == 0)
            errors.Add("Add at least one node.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in workflow.Nodes)
        {
            if (string.IsNullOrWhiteSpace(node.Id) || !ids.Add(node.Id))
                errors.Add("Each node needs its own id.");
            if (!ProductInfo.AllowedNodeTypes.Contains(node.Type, StringComparer.Ordinal))
                errors.Add($"Node type '{node.Type}' is not allowed.");
        }

        foreach (var edge in workflow.Edges)
        {
            if (workflow.Nodes.All(n => n.Id != edge.Source) || workflow.Nodes.All(n => n.Id != edge.Target))
                errors.Add("An edge points at a missing node.");
            if (edge.Source == edge.Target)
                errors.Add("A node cannot connect to itself.");
            if (edge.When is not ("always" or "true" or "false"))
                errors.Add("An edge has an invalid condition.");
        }

        if (HasCycle(workflow))
            errors.Add("Workflow contains a cycle.");

        var fileNodes = workflow.Nodes.Where(n => n.Type is NodeTypes.ListFolder or NodeTypes.ReadFile or NodeTypes.CopyFile or NodeTypes.MoveFile or NodeTypes.WriteFile or NodeTypes.DeleteFile).ToList();
        if (fileNodes.Count > 0 && workflow.AllowedRoots.Count == 0)
            errors.Add("File steps need at least one allowed folder.");

        foreach (var root in workflow.AllowedRoots)
        {
            if (!PathSandbox.TryResolve(root, [root], out _, out var error))
                errors.Add(error ?? "An allowed folder is invalid.");
        }

        foreach (var node in workflow.Nodes)
        {
            foreach (var key in new[] { "path", "from", "to" })
            {
                if (!node.Config.TryGetValue(key, out var value) || value.Contains("{{", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(value))
                    continue;
                if (!PathSandbox.TryResolve(value, workflow.AllowedRoots, out _, out var error))
                    errors.Add(error ?? "A step path is invalid.");
            }
        }

        return errors;
    }

    public static bool HasCycle(WorkflowDocument workflow)
    {
        var color = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var node in workflow.Nodes)
        {
            if (Visit(node.Id))
                return true;
        }
        return false;

        bool Visit(string id)
        {
            color.TryGetValue(id, out var state);
            if (state == 1)
                return true;
            if (state == 2)
                return false;
            color[id] = 1;
            foreach (var edge in workflow.Edges.Where(e => e.Source == id))
            {
                if (Visit(edge.Target))
                    return true;
            }
            color[id] = 2;
            return false;
        }
    }
}

public static class PathSandbox
{
    public static bool TryResolve(string? rawPath, IReadOnlyList<string> allowedRoots, out string fullPath, out string? error)
    {
        fullPath = "";
        error = null;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            error = "Path is empty.";
            return false;
        }

        var trimmed = rawPath.Trim().Trim('"');
        if (trimmed.Contains("..", StringComparison.Ordinal))
        {
            error = "Path traversal is not allowed.";
            return false;
        }

        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            error = "Network paths are not allowed.";
            return false;
        }

        if (!Path.IsPathRooted(trimmed))
        {
            error = "Use a full path inside an allowed folder.";
            return false;
        }

        var colon = trimmed.IndexOf(':');
        if (colon >= 0 && trimmed.IndexOf(':', colon + 1) >= 0)
        {
            error = "Alternate data streams are not allowed.";
            return false;
        }

        string candidate;
        try
        {
            candidate = Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = "Path is invalid.";
            return false;
        }

        if (candidate.StartsWith(@"\\", StringComparison.Ordinal) || candidate.Contains(@"\\?\", StringComparison.Ordinal))
        {
            error = "That path is outside the allowed folders.";
            return false;
        }

        if (!TryResolveLinks(candidate, out var resolved))
        {
            error = "Path is invalid.";
            return false;
        }

        foreach (var root in allowedRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            string rootFull;
            try
            {
                rootFull = Path.GetFullPath(root.Trim());
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (!TryResolveLinks(rootFull, out var rootResolved))
                continue;

            if (resolved.Equals(rootResolved, StringComparison.OrdinalIgnoreCase)
                || resolved.StartsWith(rootResolved.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                fullPath = resolved;
                return true;
            }
        }

        error = "Path is outside the allowed folders.";
        return false;
    }

    static bool TryResolveLinks(string fullPath, out string resolved)
    {
        resolved = fullPath;
        try
        {
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root))
                return false;
            var relative = Path.GetRelativePath(root, fullPath);
            if (relative is "." or "")
            {
                resolved = root;
                return true;
            }

            var segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            var current = root;
            for (var i = 0; i < segments.Length; i++)
            {
                var next = Path.Combine(current, segments[i]);
                if (!File.Exists(next) && !Directory.Exists(next))
                {
                    resolved = Path.Combine(current, string.Join(Path.DirectorySeparatorChar, segments.Skip(i)));
                    return true;
                }

                var link = File.ResolveLinkTarget(next, returnFinalTarget: true);
                if (link == null)
                {
                    current = next;
                    continue;
                }

                var target = link.FullName;
                if (!Path.IsPathRooted(target))
                    target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(next) ?? current, target));
                current = target;
            }

            resolved = current;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

public static class Templates
{
    static readonly Regex Token = new(@"\{\{\s*([A-Za-z0-9_.-]+)\s*\}\}", RegexOptions.Compiled);

    public static string Apply(string? text, RunDocument run)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        return Token.Replace(text, match =>
        {
            var key = match.Groups[1].Value;
            if (run.Variables.TryGetValue(key, out var value))
                return value;
            if (run.Inputs.TryGetValue(key, out var input))
                return input;
            return match.Value;
        });
    }
}

public static class Redaction
{
    static readonly Regex KeyPattern = new(@"\b(?:sk|gsk|rk)-[A-Za-z0-9_\-]{8,}\b", RegexOptions.Compiled);

    public static string Redact(string? text, IEnumerable<string>? secrets)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        var result = text;
        if (secrets != null)
        {
            foreach (var secret in secrets)
            {
                if (!string.IsNullOrEmpty(secret) && secret.Length >= 4)
                    result = result.Replace(secret, "[redacted]", StringComparison.Ordinal);
            }
        }
        return KeyPattern.Replace(result, "[redacted]");
    }
}

public static class DiagnosticLog
{
    public static void Append(string dataRoot, string message, IEnumerable<string>? secrets)
    {
        Directory.CreateDirectory(dataRoot);
        var line = DateTimeOffset.Now.ToString("u") + " " + Redaction.Redact(message, secrets) + Environment.NewLine;
        File.AppendAllText(Path.Combine(dataRoot, "diagnostic.log"), line);
    }
}

public static class CrashLog
{
    static readonly object Gate = new();
    static readonly List<string> Breadcrumbs = [];
    static readonly List<string> Secrets = [];
    static string? Root;
    static string? WorkflowId;
    static string? RunId;
    static string? NodeId;

    public static string Role { get; set; } = "studio";

    public static void Use(string dataRoot)
    {
        lock (Gate)
        {
            Root = dataRoot;
            Breadcrumbs.Clear();
            Secrets.Clear();
            WorkflowId = null;
            RunId = null;
            NodeId = null;
        }
    }

    public static void SetSecrets(IEnumerable<string>? secrets)
    {
        lock (Gate)
        {
            Secrets.Clear();
            if (secrets == null)
                return;
            foreach (var secret in secrets)
            {
                if (!string.IsNullOrEmpty(secret))
                    Secrets.Add(secret);
            }
        }
    }

    public static void Remember(string? secret)
    {
        if (string.IsNullOrEmpty(secret))
            return;
        lock (Gate)
            Secrets.Add(secret);
    }

    public static void SetContext(string? workflowId, string? runId, string? nodeId)
    {
        lock (Gate)
        {
            WorkflowId = workflowId;
            RunId = runId;
            NodeId = nodeId;
        }
    }

    public static void Trace(string operation, string? dataRoot = null)
    {
        try
        {
            lock (Gate)
            {
                var root = dataRoot ?? Root;
                if (string.IsNullOrWhiteSpace(root))
                    return;
                var line = Stamp() + " " + Role + " " + operation;
                Breadcrumbs.Add(line);
                if (Breadcrumbs.Count > 40)
                    Breadcrumbs.RemoveAt(0);
                AppendSession(root, line);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static string Fail(string operation, Exception exception, string? dataRoot = null)
    {
        try
        {
            lock (Gate)
            {
                var root = dataRoot ?? Root;
                if (string.IsNullOrWhiteSpace(root))
                    return "";
                var secrets = Secrets.ToArray();
                var cause = Cause(operation, exception);
                var directory = Path.Combine(root, "crashes");
                Directory.CreateDirectory(directory);
                var path = NextPath(directory);
                var dialog = "Flow Automatico hit a problem during " + operation + ". The details are in " + path;
                var record = new CrashRecord
                {
                    When = Stamp(),
                    Version = ProductInfo.Version,
                    Role = Role,
                    Operation = Clean(operation, secrets),
                    WorkflowId = WorkflowId,
                    RunId = RunId,
                    NodeId = NodeId,
                    Cause = cause,
                    ExceptionType = exception.GetType().FullName ?? exception.GetType().Name,
                    Message = Clean(exception.Message, secrets),
                    Stack = Clean(StackOf(exception), secrets),
                    Inner = Inners(exception, secrets),
                    Breadcrumbs = Breadcrumbs.Select(line => Clean(line, secrets)).ToList(),
                    Dialog = dialog
                };
                File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(record, JsonOptions.File));
                AppendSession(root, Stamp() + " " + Role + " FAIL " + operation + " " + cause);
                return dialog;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    static string Cause(string operation, Exception exception)
    {
        for (Exception? current = exception; current != null; current = current.InnerException)
        {
            var name = current.GetType().Name;
            if (name is "AiNetworkException" or "HttpRequestException" or "SocketException" or "TimeoutException" or "TaskCanceledException" or "OperationCanceledException")
                return "network";
            if (name is "IOException" or "UnauthorizedAccessException" or "DriveNotFoundException")
                return "disk";
            if (name is "PathRejectedException")
                return "path";
            if (name.Contains("Approval", StringComparison.Ordinal))
                return "approval";
            if (name.Contains("License", StringComparison.Ordinal))
                return "license";
            if (name.Contains("Update", StringComparison.Ordinal))
                return "update";
            if (name.StartsWith("Ai", StringComparison.Ordinal))
                return "provider";
        }

        if (operation.Contains("license", StringComparison.OrdinalIgnoreCase))
            return "license";
        if (operation.Contains("update", StringComparison.OrdinalIgnoreCase))
            return "update";
        if (operation.Contains("approval", StringComparison.OrdinalIgnoreCase))
            return "approval";
        if (operation.Contains("provider", StringComparison.OrdinalIgnoreCase))
            return "provider";
        return "unhandled";
    }

    static List<CrashInner> Inners(Exception exception, string[] secrets)
    {
        var inners = new List<CrashInner>();
        for (var current = exception.InnerException; current != null && inners.Count < 8; current = current.InnerException)
        {
            inners.Add(new CrashInner
            {
                ExceptionType = current.GetType().FullName ?? current.GetType().Name,
                Message = Clean(current.Message, secrets),
                Stack = Clean(StackOf(current), secrets)
            });
        }
        return inners;
    }

    static string StackOf(Exception exception)
    {
        var detailed = new System.Diagnostics.StackTrace(exception, true).ToString();
        if (!string.IsNullOrWhiteSpace(detailed))
            return detailed.Trim();
        return exception.StackTrace ?? "";
    }

    static string Clean(string? text, IEnumerable<string> secrets) => Redaction.Redact(text, secrets);

    static string Stamp() => DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm:ss'Z'");

    static string NextPath(string directory)
    {
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
        var path = Path.Combine(directory, "crash-" + stamp + ".json");
        var suffix = 1;
        while (File.Exists(path))
        {
            path = Path.Combine(directory, "crash-" + stamp + "-" + suffix + ".json");
            suffix++;
        }
        return path;
    }

    static void AppendSession(string dataRoot, string line)
    {
        var directory = Path.Combine(dataRoot, "crashes");
        Directory.CreateDirectory(directory);
        File.AppendAllText(Path.Combine(directory, "session.log"), line + Environment.NewLine);
    }

    sealed class CrashRecord
    {
        public string When { get; set; } = "";
        public string Version { get; set; } = "";
        public string Role { get; set; } = "";
        public string Operation { get; set; } = "";
        public string? WorkflowId { get; set; }
        public string? RunId { get; set; }
        public string? NodeId { get; set; }
        public string Cause { get; set; } = "";
        public string ExceptionType { get; set; } = "";
        public string Message { get; set; } = "";
        public string Stack { get; set; } = "";
        public List<CrashInner> Inner { get; set; } = [];
        public List<string> Breadcrumbs { get; set; } = [];
        public string Dialog { get; set; } = "";
    }

    sealed class CrashInner
    {
        public string ExceptionType { get; set; } = "";
        public string Message { get; set; } = "";
        public string Stack { get; set; } = "";
    }
}

public static class WorkflowExport
{
    public static string ToJson(WorkflowDocument workflow, IReadOnlyList<string> secrets)
    {
        var copy = System.Text.Json.JsonSerializer.Deserialize<WorkflowDocument>(
            System.Text.Json.JsonSerializer.Serialize(workflow, JsonOptions.File), JsonOptions.File)
            ?? new WorkflowDocument();
        foreach (var node in copy.Nodes)
        {
            foreach (var key in node.Config.Keys.ToList())
                node.Config[key] = Redaction.Redact(node.Config[key], secrets);
        }
        copy.Description = Redaction.Redact(copy.Description, secrets);
        return System.Text.Json.JsonSerializer.Serialize(copy, JsonOptions.File);
    }

    public static string SettingsJson(SettingsDocument settings) =>
        System.Text.Json.JsonSerializer.Serialize(settings, JsonOptions.File);
}
