using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Messages;
using ChatBackend.Hubs;
using ChatBackend.Models;
using Microsoft.AspNetCore.SignalR;

namespace ChatBackend.Services;

public interface IInferenceService
{
    Task<SendMessageResponse> RunInferenceAsync(
        Conversation conversation,
        string userMessage,
        IHubContext<ChatHub> hubContext,
        string connectionId,
        CancellationToken ct = default);
}

public class InferenceService : IInferenceService
{
    private readonly AnthropicClient _anthropic;
    private readonly IMcpToolClient _toolClient;
    private readonly IConversationService _conversationService;
    private readonly IConfiguration _config;
    private readonly ILogger<InferenceService> _logger;

    // Tool definitions. Tool implicitly converts to ToolUnion via the SDK.
    // InputSchema.Type is auto-set to "object" — don't set it manually.
    // Properties values must be JsonElement (not anonymous objects).
    private static readonly IReadOnlyList<ToolUnion> _tools =
    [
        new Tool
        {
            Name        = "web_search",
            Description = "Search the web for current information. Use for recent events or uncertain facts.",
            InputSchema = new()
            {
                Properties = new Dictionary<string, JsonElement>
                {
                    ["query"] = JsonSerializer.SerializeToElement(
                        new { type = "string", description = "The search query" }),
                },
                Required = ["query"],
            },
        },
        new Tool
        {
            Name        = "file_retrieval",
            Description = "Retrieve a file by name or path from the document store.",
            InputSchema = new()
            {
                Properties = new Dictionary<string, JsonElement>
                {
                    ["file_path"] = JsonSerializer.SerializeToElement(
                        new { type = "string", description = "Path or name of the file" }),
                },
                Required = ["file_path"],
            },
        },
        new Tool
        {
            Name        = "data_lookup",
            Description = "Query structured data from a named dataset.",
            InputSchema = new()
            {
                Properties = new Dictionary<string, JsonElement>
                {
                    ["dataset"] = JsonSerializer.SerializeToElement(
                        new { type = "string", description = "Name of the dataset" }),
                    ["query"]   = JsonSerializer.SerializeToElement(
                        new { type = "string", description = "Query or filter to apply" }),
                },
                Required = ["dataset", "query"],
            },
        },
    ];

    public InferenceService(
        AnthropicClient anthropic,
        IMcpToolClient toolClient,
        IConversationService conversationService,
        IConfiguration config,
        ILogger<InferenceService> logger)
    {
        _anthropic           = anthropic;
        _toolClient          = toolClient;
        _conversationService = conversationService;
        _config              = config;
        _logger              = logger;
    }

    public async Task<SendMessageResponse> RunInferenceAsync(
        Conversation conversation,
        string userMessage,
        IHubContext<ChatHub> hubContext,
        string connectionId,
        CancellationToken ct = default)
    {
        var model     = _config["Anthropic:Model"] ?? "claude-sonnet-4-20250514";
        var maxTokens = _config.GetValue<int>("Anthropic:MaxTokens", 4096);
        var system    = _config["Anthropic:SystemPrompt"] ?? "You are a helpful assistant.";

        // Build message list from stored conversation history
        var messages = BuildMessageList(conversation.Messages);
        messages.Add(new MessageParam { Role = Role.User, Content = userMessage });

        var toolCallRecords = new List<ToolCallRecord>();
        var responseId      = Guid.NewGuid().ToString();
        var fullResponse    = new StringBuilder();
        long inputTokens = 0, outputTokens = 0;

        // ── Agentic loop ─────────────────────────────────────────────────────
        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var streamParams = new MessageCreateParams
            {
                Model     = model,
                MaxTokens = maxTokens,
                System    = system,
                Messages  = messages,
                Tools     = _tools,
            };

            // Stream tokens to frontend via SignalR, then get full aggregated message
            Message aggregated;

            {
                // We need the Aggregate() result — iterate the stream ourselves
                // while also forwarding tokens, then call non-streaming for tool blocks.
                // Strategy: stream for tokens → then call Create() for structured result.
                // (Double-call is acceptable because the streaming result doesn't expose
                //  typed tool_use blocks through the TryPick* API in this SDK version.)

                await foreach (var evt in _anthropic.Messages.CreateStreaming(streamParams)
                                                             .WithCancellation(ct))
                {
                    if (evt.TryPickContentBlockDelta(out var blockDelta) &&
                        blockDelta.Delta.TryPickText(out var textDelta) &&
                        !string.IsNullOrEmpty(textDelta.Text))
                    {
                        fullResponse.Append(textDelta.Text);
                        await hubContext.Clients.Client(connectionId).SendAsync(
                            "StreamToken",
                            new StreamTokenEvent
                            {
                                ConversationId = conversation.Id,
                                MessageId      = responseId,
                                Token          = textDelta.Text,
                            }, ct);
                    }

                    if (evt.TryPickStart(out var startEvt))
                        inputTokens = startEvt.Message.Usage.InputTokens;

                    if (evt.TryPickDelta(out var deltaEvt))
                        outputTokens += deltaEvt.Usage.OutputTokens;
                }

                // Get the full structured response to inspect content blocks
                aggregated = await _anthropic.Messages.Create(streamParams, ct);
            }

            // ── Check for tool_use blocks ─────────────────────────────────
            var toolUseBlocks = new List<ToolUseBlock>();
            foreach (var block in aggregated.Content)
            {
                if (block.TryPickToolUse(out var tu))
                    toolUseBlocks.Add(tu!);
            }

            if (aggregated.StopReason?.Value != "tool_use" || toolUseBlocks.Count == 0)
                break; // no more tool calls — done

            // ── Rebuild assistant content for the echo turn ───────────────
            var assistantContent = new List<ContentBlockParam>();
            foreach (var block in aggregated.Content)
            {
                if (block.TryPickText(out var textBlock))
                    assistantContent.Add(new TextBlockParam { Text = textBlock!.Text });
                else if (block.TryPickToolUse(out var tuBlock))
                    assistantContent.Add(new ToolUseBlockParam
                    {
                        ID    = tuBlock!.ID,
                        Name  = tuBlock.Name,
                        Input = tuBlock.Input,
                    });
            }

            messages.Add(new MessageParam
            {
                Role    = Role.Assistant,
                Content = assistantContent,
            });

            // ── Execute each tool and collect results ─────────────────────
            var toolResults = new List<ContentBlockParam>();

            foreach (var tu in toolUseBlocks)
            {
                var inputJson = JsonSerializer.Serialize(
                    tu.Input as object ?? new { }, JsonOptions);

                await hubContext.Clients.Client(connectionId).SendAsync("ToolCallStart",
                    new ToolCallStartEvent
                    {
                        ConversationId = conversation.Id,
                        ToolCallId     = tu.ID,
                        ToolName       = tu.Name,
                        Input          = inputJson,
                    }, ct);

                var sw  = System.Diagnostics.Stopwatch.StartNew();
                var res = await _toolClient.CallToolAsync(
                    tu.Name,
                    tu.Input as object ?? new { },
                    ct);
                sw.Stop();

                var resultJson = JsonSerializer.Serialize(
                    res.Result ?? res.Error ?? "no result", JsonOptions);

                toolCallRecords.Add(new ToolCallRecord
                {
                    ToolCallId = tu.ID,
                    ToolName   = tu.Name,
                    Input      = inputJson,
                    Output     = resultJson,
                    Success    = res.Success,
                    DurationMs = (int)sw.ElapsedMilliseconds,
                });

                await hubContext.Clients.Client(connectionId).SendAsync("ToolCallComplete",
                    new ToolCallCompleteEvent
                    {
                        ConversationId = conversation.Id,
                        ToolCallId     = tu.ID,
                        ToolName       = tu.Name,
                        Success        = res.Success,
                        DurationMs     = (int)sw.ElapsedMilliseconds,
                    }, ct);

                // ToolResultBlockParam.Content is a string-or-list union;
                // plain string implicitly converts.
                toolResults.Add(new ToolResultBlockParam
                {
                    ToolUseID = tu.ID,
                    Content   = resultJson,
                });
            }

            // Inject tool results as next user turn and loop
            messages.Add(new MessageParam { Role = Role.User, Content = toolResults });

            _logger.LogInformation("Tool loop: ran {Count} tool(s), continuing", toolUseBlocks.Count);
        }

        // ── Persist to conversation ──────────────────────────────────────────
        conversation.Messages.Add(new ConversationMessage { Role = "user",      Content = userMessage });
        conversation.Messages.Add(new ConversationMessage
        {
            Id         = responseId,
            Role       = "assistant",
            Content    = fullResponse.ToString(),
            ToolCalls  = toolCallRecords.Count > 0 ? toolCallRecords : null,
            TokenCount = (int)outputTokens,
        });
        conversation.Metadata.TotalTokensUsed += (int)(inputTokens + outputTokens);
        await _conversationService.SaveAsync(conversation);

        // ── Notify frontend complete ─────────────────────────────────────────
        await hubContext.Clients.Client(connectionId).SendAsync("StreamComplete",
            new StreamCompleteEvent
            {
                ConversationId = conversation.Id,
                MessageId      = responseId,
                TokenUsage     = new TokenUsage
                {
                    InputTokens  = (int)inputTokens,
                    OutputTokens = (int)outputTokens,
                },
                ToolCallsUsed = toolCallRecords,
            }, ct);

        return new SendMessageResponse
        {
            ConversationId = conversation.Id,
            MessageId      = responseId,
            Content        = fullResponse.ToString(),
            ToolCallsUsed  = toolCallRecords,
            TokenUsage     = new TokenUsage
            {
                InputTokens  = (int)inputTokens,
                OutputTokens = (int)outputTokens,
            },
        };
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private static List<MessageParam> BuildMessageList(IEnumerable<ConversationMessage> stored)
        => stored
            .Where(m => m.Role is "user" or "assistant")
            .Select(m => new MessageParam
            {
                Role    = m.Role == "user" ? Role.User : Role.Assistant,
                Content = m.Content,
            })
            .ToList();
}
