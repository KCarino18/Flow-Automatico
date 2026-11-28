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

            if (candidate.Equals(rootFull, StringComparison.OrdinalIgnoreCase)
                || candidate.StartsWith(rootFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                fullPath = candidate;
                return true;
            }
        }

        error = "Path is outside the allowed folders.";
        return false;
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
