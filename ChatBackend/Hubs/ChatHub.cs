using ChatBackend.Models;
using ChatBackend.Services;
using Microsoft.AspNetCore.SignalR;

namespace ChatBackend.Hubs;

/// <summary>
/// SignalR hub that manages real-time connections between the React frontend
/// and the inference pipeline. Each client connection maps to a browser tab/session.
///
/// Client → Server methods:  SendMessage, JoinConversation
/// Server → Client events:   StreamToken, ToolCallStart, ToolCallComplete, StreamComplete, StreamError
/// </summary>
public class ChatHub : Hub
{
    private readonly IInferenceService _inferenceService;
    private readonly IConversationService _conversationService;
    private readonly ILogger<ChatHub> _logger;

    public ChatHub(
        IInferenceService inferenceService,
        IConversationService conversationService,
        ILogger<ChatHub> logger)
    {
        _inferenceService = inferenceService;
        _conversationService = conversationService;
        _logger = logger;
    }

    // ─── Connection Lifecycle ─────────────────────────────────────────────────

    public override async Task OnConnectedAsync()
    {
        _logger.LogInformation("Client connected: {ConnectionId}", Context.ConnectionId);
        await Clients.Caller.SendAsync("Connected", new
        {
            ConnectionId = Context.ConnectionId,
            Message = "Connected to ChatBackend"
        });
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        _logger.LogInformation("Client disconnected: {ConnectionId}", Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    // ─── Client → Server: Join a conversation group ───────────────────────────

    /// <summary>
    /// Allows a client to subscribe to a specific conversation's events.
    /// Useful when multiple tabs share the same conversation.
    /// </summary>
    public async Task JoinConversation(string conversationId)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, $"conv:{conversationId}");
        _logger.LogDebug("{ConnectionId} joined conversation {ConvId}", Context.ConnectionId, conversationId);
    }

    public async Task LeaveConversation(string conversationId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"conv:{conversationId}");
    }

    // ─── Client → Server: Send a message ─────────────────────────────────────

    /// <summary>
    /// Primary message handler. The frontend calls this via SignalR instead of
    /// a REST endpoint, so the streaming response flows back over the same connection.
    /// </summary>
    public async Task SendMessage(SendMessageRequest request)
    {
        var connectionId = Context.ConnectionId;
        _logger.LogInformation(
            "SendMessage from {ConnectionId}, ConvId={ConvId}, Content={Content}",
            connectionId, request.ConversationId, request.Content[..Math.Min(80, request.Content.Length)]);

        try
        {
            // Validate
            if (string.IsNullOrWhiteSpace(request.Content))
            {
                await Clients.Caller.SendAsync("StreamError", new StreamErrorEvent
                {
                    ConversationId = request.ConversationId ?? "",
                    Error = "Message content cannot be empty"
                });
                return;
            }

            // Get or create conversation
            var conversation = await _conversationService.GetOrCreateAsync(request.ConversationId);

            // Run the inference loop (streams tokens back via hubContext internally)
            var hubContext = Context.GetHttpContext()?.RequestServices
                .GetRequiredService<IHubContext<ChatHub>>();

            if (hubContext == null)
            {
                await Clients.Caller.SendAsync("StreamError", new StreamErrorEvent
                {
                    ConversationId = conversation.Id,
                    Error = "Internal server error: Hub context unavailable"
                });
                return;
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));

            await _inferenceService.RunInferenceAsync(
                conversation,
                request.Content,
                hubContext,
                connectionId,
                cts.Token);
        }
        catch (OperationCanceledException)
        {
            await Clients.Caller.SendAsync("StreamError", new StreamErrorEvent
            {
                ConversationId = request.ConversationId ?? "",
                Error = "Request timed out after 5 minutes"
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in SendMessage for connection {ConnectionId}", connectionId);
            await Clients.Caller.SendAsync("StreamError", new StreamErrorEvent
            {
                ConversationId = request.ConversationId ?? "",
                Error = "An unexpected error occurred. Please try again."
            });
        }
    }
}
