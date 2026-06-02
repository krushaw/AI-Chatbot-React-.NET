using System.Text.Json.Serialization;

namespace ChatBackend.Models;

// ─────────────────────────────────────────────
//  Conversation & Message Models
// ─────────────────────────────────────────────

public class Conversation
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public List<ConversationMessage> Messages { get; set; } = [];
    public ConversationMetadata Metadata { get; set; } = new();
}

public class ConversationMetadata
{
    public string Title { get; set; } = "New Conversation";
    public int TotalTokensUsed { get; set; }
    public int MessageCount { get; set; }
}

public class ConversationMessage
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Role { get; set; } = string.Empty;   // "user" | "assistant" | "tool"
    public string Content { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public List<ToolCallRecord>? ToolCalls { get; set; }
    public int? TokenCount { get; set; }
}

public class ToolCallRecord
{
    public string ToolCallId { get; set; } = string.Empty;
    public string ToolName { get; set; } = string.Empty;
    public string Input { get; set; } = string.Empty;   // JSON string
    public string? Output { get; set; }                 // JSON string
    public bool Success { get; set; }
    public int DurationMs { get; set; }
}

// ─────────────────────────────────────────────
//  REST API Request / Response DTOs
// ─────────────────────────────────────────────

public class SendMessageRequest
{
    [JsonPropertyName("conversationId")]
    public string? ConversationId { get; set; }

    [JsonPropertyName("content")]
    public string Content { get; set; } = string.Empty;

    [JsonPropertyName("stream")]
    public bool Stream { get; set; } = true;
}

public class SendMessageResponse
{
    [JsonPropertyName("conversationId")]
    public string ConversationId { get; set; } = string.Empty;

    [JsonPropertyName("messageId")]
    public string MessageId { get; set; } = string.Empty;

    [JsonPropertyName("content")]
    public string Content { get; set; } = string.Empty;

    [JsonPropertyName("toolCallsUsed")]
    public List<ToolCallRecord> ToolCallsUsed { get; set; } = [];

    [JsonPropertyName("tokenUsage")]
    public TokenUsage TokenUsage { get; set; } = new();
}

public class TokenUsage
{
    [JsonPropertyName("inputTokens")]
    public int InputTokens { get; set; }

    [JsonPropertyName("outputTokens")]
    public int OutputTokens { get; set; }
}

public class CreateConversationResponse
{
    [JsonPropertyName("conversationId")]
    public string ConversationId { get; set; } = string.Empty;

    [JsonPropertyName("createdAt")]
    public DateTime CreatedAt { get; set; }
}

public class ConversationHistoryResponse
{
    [JsonPropertyName("conversationId")]
    public string ConversationId { get; set; } = string.Empty;

    [JsonPropertyName("messages")]
    public List<ConversationMessage> Messages { get; set; } = [];

    [JsonPropertyName("metadata")]
    public ConversationMetadata Metadata { get; set; } = new();
}

// ─────────────────────────────────────────────
//  SignalR Hub Event Payloads
// ─────────────────────────────────────────────

/// <summary>
/// Sent to the client when a token is streamed from the LLM.
/// </summary>
public class StreamTokenEvent
{
    [JsonPropertyName("conversationId")]
    public string ConversationId { get; set; } = string.Empty;

    [JsonPropertyName("messageId")]
    public string MessageId { get; set; } = string.Empty;

    [JsonPropertyName("token")]
    public string Token { get; set; } = string.Empty;
}

/// <summary>
/// Sent to the client when a tool call begins (so the UI can show a loading indicator).
/// </summary>
public class ToolCallStartEvent
{
    [JsonPropertyName("conversationId")]
    public string ConversationId { get; set; } = string.Empty;

    [JsonPropertyName("toolCallId")]
    public string ToolCallId { get; set; } = string.Empty;

    [JsonPropertyName("toolName")]
    public string ToolName { get; set; } = string.Empty;

    [JsonPropertyName("input")]
    public string Input { get; set; } = string.Empty;
}

/// <summary>
/// Sent to the client when a tool call completes.
/// </summary>
public class ToolCallCompleteEvent
{
    [JsonPropertyName("conversationId")]
    public string ConversationId { get; set; } = string.Empty;

    [JsonPropertyName("toolCallId")]
    public string ToolCallId { get; set; } = string.Empty;

    [JsonPropertyName("toolName")]
    public string ToolName { get; set; } = string.Empty;

    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("durationMs")]
    public int DurationMs { get; set; }
}

/// <summary>
/// Sent to the client when the full response is complete.
/// </summary>
public class StreamCompleteEvent
{
    [JsonPropertyName("conversationId")]
    public string ConversationId { get; set; } = string.Empty;

    [JsonPropertyName("messageId")]
    public string MessageId { get; set; } = string.Empty;

    [JsonPropertyName("tokenUsage")]
    public TokenUsage TokenUsage { get; set; } = new();

    [JsonPropertyName("toolCallsUsed")]
    public List<ToolCallRecord> ToolCallsUsed { get; set; } = [];
}

/// <summary>
/// Sent to the client if an error occurs mid-stream.
/// </summary>
public class StreamErrorEvent
{
    [JsonPropertyName("conversationId")]
    public string ConversationId { get; set; } = string.Empty;

    [JsonPropertyName("error")]
    public string Error { get; set; } = string.Empty;
}

// ─────────────────────────────────────────────
//  MCP Tool Server DTOs (FastAPI calls)
// ─────────────────────────────────────────────

public class McpToolCallRequest
{
    [JsonPropertyName("tool_name")]
    public string ToolName { get; set; } = string.Empty;

    [JsonPropertyName("input")]
    public object Input { get; set; } = new();
}

public class McpToolCallResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("result")]
    public object? Result { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}
