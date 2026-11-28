using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace FlowAutomatico;

public sealed class AiMessage
{
    public string Role { get; init; } = "user";
    public string Content { get; init; } = "";
}

public sealed class GenerateRequest
{
    public string Provider { get; init; } = "";
    public string Model { get; init; } = "";
    public IReadOnlyList<AiMessage> Messages { get; init; } = [];
    public string? SchemaJson { get; init; }
    public decimal BudgetUsd { get; init; } = 1m;
    public int TimeoutSeconds { get; init; } = 60;
    public int MaxRetries { get; init; } = 2;
    public string OllamaBase { get; init; } = "http://127.0.0.1:11434";
    public string LmStudioBase { get; init; } = "http://127.0.0.1:1234";
    public int TextLength => Messages.Sum(m => m.Content.Length);
}

public sealed class GenerateResult
{
    public string Text { get; init; } = "";
    public int InputTokens { get; init; }
    public int OutputTokens { get; init; }
}

public sealed class ProviderCapabilities
{
    public bool StructuredSchema { get; init; }
    public bool Local { get; init; }
    public string Notice { get; init; } = "";
}

public class AiException : Exception
{
    public AiException(string message) : base(message) { }
    public AiException(string message, Exception inner) : base(message, inner) { }
}
public sealed class AiAuthenticationException : AiException
{
    public AiAuthenticationException() : base("authentication") { }
}
public sealed class AiRateLimitException : AiException
{
    public AiRateLimitException() : base("rate limit") { }
}
public sealed class AiNetworkException : AiException
{
    public AiNetworkException() : base("network") { }
    public AiNetworkException(Exception inner) : base("network", inner) { }
}
public sealed class AiMalformedException : AiException
{
    public AiMalformedException() : base("malformed") { }
    public AiMalformedException(Exception inner) : base("malformed", inner) { }
}
public sealed class AiBudgetException : AiException
{
    public AiBudgetException(string message) : base(message) { }
}

public interface IAiClient
{
    Task<GenerateResult> GenerateAsync(GenerateRequest request, CancellationToken cancellationToken);
}

public static class CostEstimate
{
    public static decimal Usd(string provider, int characters)
    {
        var tokens = Math.Max(1, characters / 4);
        var perThousand = provider.ToLowerInvariant() switch
        {
            "openai" => 0.01m,
            "anthropic" => 0.015m,
            "gemini" => 0.005m,
            "ollama" => 0m,
            "lmstudio" => 0m,
            _ => 0.01m
        };
        return perThousand * tokens / 1000m;
    }
}

public static class ProviderCatalog
{
    public static ProviderCapabilities Describe(string provider) => provider.ToLowerInvariant() switch
    {
        "openai" => new() { StructuredSchema = true, Local = false, Notice = "OpenAI API. A ChatGPT subscription does not include API access. You pay OpenAI directly." },
        "anthropic" => new() { StructuredSchema = false, Local = false, Notice = "Anthropic API. A Claude subscription may not include API access. You pay Anthropic directly." },
        "gemini" => new() { StructuredSchema = true, Local = false, Notice = "Gemini API. A consumer Gemini subscription may not include API access. You pay Google directly." },
        "ollama" => new() { StructuredSchema = false, Local = true, Notice = "Local Ollama on this PC. The default address is loopback and nothing is sent to KC Labs." },
        "lmstudio" => new() { StructuredSchema = false, Local = true, Notice = "Local LM Studio on this PC. The default address is loopback and nothing is sent to KC Labs." },
        _ => new() { Notice = "Unknown provider." }
    };

    public static IReadOnlyList<string> Names { get; } = ["ollama", "lmstudio", "openai", "anthropic", "gemini"];
}

public static class LocalAddress
{
    public static bool TryNormalize(string? text, string fallback, out string normalized)
    {
        var value = string.IsNullOrWhiteSpace(text) ? fallback : text.Trim();
        normalized = value.TrimEnd('/');
        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri))
            return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return false;
        return uri.IsLoopback;
    }
}

public sealed class AiRouter : IAiClient
{
    static readonly HttpClient Shared = new() { Timeout = Timeout.InfiniteTimeSpan };
    readonly Func<string, HttpClient> _clients;
    readonly ISecretStore _secrets;

    public AiRouter(ISecretStore secrets, Func<string, HttpClient>? clients = null)
    {
        _secrets = secrets;
        _clients = clients ?? (_ => Shared);
    }

    public async Task<GenerateResult> GenerateAsync(GenerateRequest request, CancellationToken cancellationToken)
    {
        CrashLog.Trace("provider call");
        var estimate = CostEstimate.Usd(request.Provider, request.TextLength);
        if (estimate > request.BudgetUsd)
            throw new AiBudgetException($"Estimated cost {estimate:0.000} USD is above the budget of {request.BudgetUsd:0.00} USD.");

        var attempts = 0;
        while (true)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, request.TimeoutSeconds)));
            try
            {
                return request.Provider.ToLowerInvariant() switch
                {
                    "openai" => await ChatCompletionsAsync("https://api.openai.com/v1/chat/completions", Bearer(request.Provider), request, true, timeout.Token).ConfigureAwait(false),
                    "lmstudio" => await ChatCompletionsAsync(LocalBase(request.LmStudioBase, "http://127.0.0.1:1234") + "/v1/chat/completions", null, request, false, timeout.Token).ConfigureAwait(false),
                    "anthropic" => await AnthropicAsync(request, timeout.Token).ConfigureAwait(false),
                    "gemini" => await GeminiAsync(request, timeout.Token).ConfigureAwait(false),
                    "ollama" => await OllamaAsync(request, timeout.Token).ConfigureAwait(false),
                    _ => throw new AiException("Choose a supported AI provider.")
                };
            }
            catch (Exception ex) when (ex is AiRateLimitException or AiNetworkException or HttpRequestException or TaskCanceledException)
            {
                if (ex is TaskCanceledException && cancellationToken.IsCancellationRequested)
                    throw;
                if (attempts >= request.MaxRetries)
                    throw ex is TaskCanceledException or HttpRequestException ? new AiNetworkException(ex) : ex;
                attempts++;
                await Task.Delay(TimeSpan.FromMilliseconds(20 * attempts), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    async Task<GenerateResult> ChatCompletionsAsync(string url, string? bearer, GenerateRequest request, bool schema, CancellationToken cancellationToken)
    {
        var payload = new Dictionary<string, object?>
        {
            ["model"] = request.Model,
            ["messages"] = request.Messages.Select(m => new { role = m.Role, content = m.Content }).ToArray()
        };
        if (schema && !string.IsNullOrWhiteSpace(request.SchemaJson))
        {
            payload["response_format"] = new { type = "json_object" };
            payload["messages"] = request.Messages.Select(m => new { role = m.Role, content = m.Content + "\nRespond with JSON." }).ToArray();
        }
        var body = await SendAsync(url, JsonSerializer.Serialize(payload), request, bearer, null, cancellationToken).ConfigureAwait(false);
        return new GenerateResult { Text = ReadPath(body, root => root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "") };
    }

    async Task<GenerateResult> AnthropicAsync(GenerateRequest request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(new
        {
            model = request.Model,
            max_tokens = 1024,
            messages = request.Messages.Select(m => new { role = m.Role == "system" ? "user" : m.Role, content = m.Content }).ToArray()
        });
        var headers = new Dictionary<string, string>
        {
            ["x-api-key"] = RequireKey("anthropic"),
            ["anthropic-version"] = "2023-06-01"
        };
        var body = await SendAsync("https://api.anthropic.com/v1/messages", payload, request, null, headers, cancellationToken).ConfigureAwait(false);
        return new GenerateResult { Text = ReadPath(body, root => root.GetProperty("content")[0].GetProperty("text").GetString() ?? "") };
    }

    async Task<GenerateResult> GeminiAsync(GenerateRequest request, CancellationToken cancellationToken)
    {
        var model = string.IsNullOrWhiteSpace(request.Model) ? "gemini-2.0-flash" : request.Model;
        var payload = new Dictionary<string, object?>
        {
            ["contents"] = new[] { new { parts = new[] { new { text = string.Join("\n", request.Messages.Select(m => m.Content)) } } } }
        };
        if (!string.IsNullOrWhiteSpace(request.SchemaJson))
            payload["generationConfig"] = new { responseMimeType = "application/json" };
        var body = await SendAsync(
            "https://generativelanguage.googleapis.com/v1beta/models/" + Uri.EscapeDataString(model) + ":generateContent",
            JsonSerializer.Serialize(payload),
            request,
            null,
            new Dictionary<string, string> { ["x-goog-api-key"] = RequireKey("gemini") },
            cancellationToken).ConfigureAwait(false);
        return new GenerateResult { Text = ReadPath(body, root => root.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString() ?? "") };
    }

    async Task<GenerateResult> OllamaAsync(GenerateRequest request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(new
        {
            model = request.Model,
            stream = false,
            messages = request.Messages.Select(m => new { role = m.Role, content = m.Content }).ToArray()
        });
        var body = await SendAsync(LocalBase(request.OllamaBase, "http://127.0.0.1:11434") + "/api/chat", payload, request, null, null, cancellationToken).ConfigureAwait(false);
        return new GenerateResult { Text = ReadPath(body, root => root.GetProperty("message").GetProperty("content").GetString() ?? "") };
    }

    async Task<string> SendAsync(string url, string json, GenerateRequest request, string? bearer, Dictionary<string, string>? headers, CancellationToken cancellationToken)
    {
        var client = _clients(request.Provider);
        using var message = new HttpRequestMessage(HttpMethod.Post, url);
        message.Content = new StringContent(json, Encoding.UTF8, "application/json");
        if (!string.IsNullOrEmpty(bearer))
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (headers != null)
        {
            foreach (var pair in headers)
                message.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
        }
        try
        {
            using var response = await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new AiAuthenticationException();
            if ((int)response.StatusCode == 429)
                throw new AiRateLimitException();
            if ((int)response.StatusCode >= 500)
                throw new AiNetworkException();
            if (!response.IsSuccessStatusCode)
                throw new AiException("The AI provider returned an error.");
            return body;
        }
        catch (HttpRequestException ex)
        {
            throw new AiNetworkException(ex);
        }
    }

    static string ReadPath(string body, Func<JsonElement, string> read)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            return read(doc.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new AiMalformedException(ex);
        }
    }

    string? Bearer(string provider)
    {
        var key = _secrets.Load(provider);
        return string.IsNullOrWhiteSpace(key) ? null : key;
    }

    string RequireKey(string provider)
    {
        var key = _secrets.Load(provider);
        if (string.IsNullOrWhiteSpace(key))
            throw new AiAuthenticationException();
        return key;
    }

    static string LocalBase(string url, string fallback)
    {
        if (!LocalAddress.TryNormalize(url, fallback, out var normalized))
            throw new AiException("Local models stay on this PC. Use 127.0.0.1 or localhost.");
        return normalized;
    }
}

public static class Planner
{
    public static string BuildPrompt(string description)
    {
        return """
            Return only a JSON object with this shape:
            {"name":"string","allowedRoots":["full path"],"nodes":[{"id":"n1","type":"manual-start","x":80,"y":80,"config":{}}],"edges":[{"id":"e1","source":"n1","target":"n2","when":"always"}]}
            Allowed node types: manual-start, folder-trigger, schedule-trigger, list-folder, read-file, copy-file, move-file, write-file, delete-file, set-variable, compare, branch, ai-extract, approval.
            File paths must be absolute and stay inside allowedRoots. Do not include shell commands. Do not include API keys.
            Task:
            """ + description.Trim();
    }

    public static WorkflowDocument Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var workflow = new WorkflowDocument
        {
            Name = root.TryGetProperty("name", out var name) ? name.GetString() ?? "Planned workflow" : "Planned workflow"
        };
        if (root.TryGetProperty("allowedRoots", out var roots) && roots.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in roots.EnumerateArray())
            {
                var path = item.GetString();
                if (!string.IsNullOrWhiteSpace(path))
                    workflow.AllowedRoots.Add(path);
            }
        }
        if (root.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in nodes.EnumerateArray())
            {
                var node = new NodeRecord
                {
                    Id = item.TryGetProperty("id", out var id) ? id.GetString() ?? Guid.NewGuid().ToString("n") : Guid.NewGuid().ToString("n"),
                    Type = item.TryGetProperty("type", out var type) ? type.GetString() ?? "" : ""
                };
                if (item.TryGetProperty("x", out var x) && x.TryGetDouble(out var dx))
                    node.X = dx;
                if (item.TryGetProperty("y", out var y) && y.TryGetDouble(out var dy))
                    node.Y = dy;
                if (item.TryGetProperty("config", out var config) && config.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in config.EnumerateObject())
                        node.Config[property.Name] = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() ?? "" : property.Value.ToString();
                }
                workflow.Nodes.Add(node);
            }
        }
        if (root.TryGetProperty("edges", out var edges) && edges.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in edges.EnumerateArray())
            {
                workflow.Edges.Add(new EdgeRecord
                {
                    Id = item.TryGetProperty("id", out var id) ? id.GetString() ?? Guid.NewGuid().ToString("n") : Guid.NewGuid().ToString("n"),
                    Source = item.TryGetProperty("source", out var source) ? source.GetString() ?? "" : "",
                    Target = item.TryGetProperty("target", out var target) ? target.GetString() ?? "" : "",
                    When = item.TryGetProperty("when", out var when) ? when.GetString() ?? "always" : "always"
                });
            }
        }
        var errors = GraphValidator.Validate(workflow);
        if (errors.Count > 0)
            throw new InvalidOperationException(string.Join(" ", errors));
        return workflow;
    }
}
