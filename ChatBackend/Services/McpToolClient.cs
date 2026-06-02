using System.Text;
using System.Text.Json;
using ChatBackend.Models;

namespace ChatBackend.Services;

public interface IMcpToolClient
{
    Task<McpToolCallResponse> CallToolAsync(string toolName, object input, CancellationToken ct = default);
    Task<List<McpToolDefinition>> GetAvailableToolsAsync(CancellationToken ct = default);
}

public class McpToolClient : IMcpToolClient
{
    private readonly HttpClient _http;
    private readonly ILogger<McpToolClient> _logger;

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false
    };

    public McpToolClient(HttpClient http, ILogger<McpToolClient> logger)
    {
        _http = http;
        _logger = logger;
    }

    public async Task<McpToolCallResponse> CallToolAsync(
        string toolName,
        object input,
        CancellationToken ct = default)
    {
        var request = new McpToolCallRequest { ToolName = toolName, Input = input };
        var json = JsonSerializer.Serialize(request, _jsonOptions);
        var content = new StringContent(json, Encoding.UTF8, "application/json");

        _logger.LogInformation("Calling MCP tool: {ToolName}", toolName);
        var sw = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            var response = await _http.PostAsync("/tools/call", content, ct);
            sw.Stop();

            var responseJson = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("MCP tool {ToolName} failed with {Status}", toolName, response.StatusCode);
                return new McpToolCallResponse
                {
                    Success = false,
                    Error = $"Tool server returned {response.StatusCode}: {responseJson}"
                };
            }

            var result = JsonSerializer.Deserialize<McpToolCallResponse>(responseJson, _jsonOptions);
            _logger.LogInformation("MCP tool {ToolName} completed in {Ms}ms", toolName, sw.ElapsedMilliseconds);
            return result ?? new McpToolCallResponse { Success = false, Error = "Empty response" };
        }
        catch (TaskCanceledException)
        {
            return new McpToolCallResponse { Success = false, Error = "Tool call timed out" };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "MCP tool {ToolName} threw an exception", toolName);
            return new McpToolCallResponse { Success = false, Error = ex.Message };
        }
    }

    public async Task<List<McpToolDefinition>> GetAvailableToolsAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _http.GetAsync("/tools", ct);
            var json = await response.Content.ReadAsStringAsync(ct);
            return JsonSerializer.Deserialize<List<McpToolDefinition>>(json, _jsonOptions) ?? [];
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not fetch tool definitions from MCP server");
            return [];
        }
    }
}

// ─── Tool Definitions (mirrors Anthropic tool schema) ────────────────────────

public class McpToolDefinition
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public McpToolInputSchema InputSchema { get; set; } = new();
}

public class McpToolInputSchema
{
    public string Type { get; set; } = "object";
    public Dictionary<string, McpToolProperty> Properties { get; set; } = [];
    public List<string> Required { get; set; } = [];
}

public class McpToolProperty
{
    public string Type { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}
