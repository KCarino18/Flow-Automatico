using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlowAutomatico;

public static class JsonOptions
{
    public static readonly JsonSerializerOptions File = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

public sealed class WorkflowDocument
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public int Version { get; set; } = 1;
    public int SchemaVersion { get; set; } = 1;
    public string Name { get; set; } = "Untitled workflow";
    public string Description { get; set; } = "";
    public List<string> AllowedRoots { get; set; } = [];
    public List<NodeRecord> Nodes { get; set; } = [];
    public List<EdgeRecord> Edges { get; set; } = [];
    public string? ScheduleTime { get; set; }
    public string? FolderTriggerPath { get; set; }
}

public sealed class NodeRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Type { get; set; } = "";
    public Dictionary<string, string> Config { get; set; } = [];
    public double X { get; set; }
    public double Y { get; set; }

    public string ConfigValue(string key, string fallback = "") =>
        Config.TryGetValue(key, out var value) ? value : fallback;
}

public sealed class EdgeRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Source { get; set; } = "";
    public string Target { get; set; } = "";
    public string When { get; set; } = "always";
}

public sealed class RunDocument
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string WorkflowId { get; set; } = "";
    public int WorkflowVersion { get; set; }
    public string Status { get; set; } = RunStatus.Pending;
    public string StartMode { get; set; } = "manual";
    public bool DryRun { get; set; }
    public Dictionary<string, string> Inputs { get; set; } = [];
    public Dictionary<string, string> Variables { get; set; } = [];
    public List<string> CompletedNodeIds { get; set; } = [];
    public string? WaitingNodeId { get; set; }
    public string? PendingSummary { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? FinishedAt { get; set; }

    [JsonIgnore]
    public string HistoryLabel => StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + "  " + Status;
}

public sealed class ActionLogDocument
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string RunId { get; set; } = "";
    public string NodeId { get; set; } = "";
    public string Action { get; set; } = "";
    public string? Before { get; set; }
    public string? After { get; set; }
    public string? UndoToken { get; set; }
    public bool Undone { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
}

public sealed class ApprovalRecord
{
    public string RunId { get; set; } = "";
    public string NodeId { get; set; } = "";
    public string Source { get; set; } = "";
    public bool Granted { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
}

public sealed class SettingsDocument
{
    public int SchemaVersion { get; set; } = 1;
    public string Provider { get; set; } = "ollama";
    public string Model { get; set; } = "";
    public string OllamaBase { get; set; } = "http://127.0.0.1:11434";
    public string LmStudioBase { get; set; } = "http://127.0.0.1:1234";
    public decimal BudgetUsd { get; set; } = 1.00m;
    public int TimeoutSeconds { get; set; } = 60;
    public int MaxRetries { get; set; } = 2;
}

public sealed class RunOutcome
{
    public string Status { get; init; } = RunStatus.Failed;
    public string? Message { get; init; }
    public string? WaitingNodeId { get; init; }
}
