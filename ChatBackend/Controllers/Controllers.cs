using ChatBackend.Hubs;
using ChatBackend.Models;
using ChatBackend.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace ChatBackend.Controllers;

// ─────────────────────────────────────────────────────────────────────────────
//  Conversations Controller
// ─────────────────────────────────────────────────────────────────────────────

[ApiController]
[Route("api/conversations")]
public class ConversationsController : ControllerBase
{
    private readonly IConversationService _conversationService;
    private readonly ILogger<ConversationsController> _logger;

    public ConversationsController(
        IConversationService conversationService,
        ILogger<ConversationsController> logger)
    {
        _conversationService = conversationService;
        _logger = logger;
    }

    /// <summary>POST /api/conversations — create a new conversation session.</summary>
    [HttpPost]
    public async Task<ActionResult<CreateConversationResponse>> Create()
    {
        var conversation = await _conversationService.GetOrCreateAsync(null);
        return Ok(new CreateConversationResponse
        {
            ConversationId = conversation.Id,
            CreatedAt = conversation.CreatedAt
        });
    }

    /// <summary>GET /api/conversations/{id} — fetch full conversation history.</summary>
    [HttpGet("{id}")]
    public async Task<ActionResult<ConversationHistoryResponse>> Get(string id)
    {
        var conversation = await _conversationService.GetAsync(id);
        if (conversation == null)
            return NotFound(new { error = $"Conversation {id} not found" });

        return Ok(new ConversationHistoryResponse
        {
            ConversationId = conversation.Id,
            Messages = conversation.Messages,
            Metadata = conversation.Metadata
        });
    }

    /// <summary>DELETE /api/conversations/{id} — delete a conversation.</summary>
    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(string id)
    {
        await _conversationService.DeleteAsync(id);
        return NoContent();
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  Messages Controller — REST fallback (non-streaming)
//  Primary path is via SignalR ChatHub.SendMessage
// ─────────────────────────────────────────────────────────────────────────────

[ApiController]
[Route("api/messages")]
public class MessagesController : ControllerBase
{
    private readonly IInferenceService _inferenceService;
    private readonly IConversationService _conversationService;
    private readonly IHubContext<ChatHub> _hubContext;
    private readonly ILogger<MessagesController> _logger;

    public MessagesController(
        IInferenceService inferenceService,
        IConversationService conversationService,
        IHubContext<ChatHub> hubContext,
        ILogger<MessagesController> logger)
    {
        _inferenceService = inferenceService;
        _conversationService = conversationService;
        _hubContext = hubContext;
        _logger = logger;
    }

    /// <summary>
    /// POST /api/messages — non-streaming REST endpoint.
    /// Useful for server-to-server calls or when WebSocket isn't available.
    /// The caller must provide a connectionId to receive streamed events,
    /// or omit it to get only the final response.
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<SendMessageResponse>> Send(
        [FromBody] SendMessageRequest request,
        [FromQuery] string? connectionId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Content))
            return BadRequest(new { error = "Content is required" });

        var conversation = await _conversationService.GetOrCreateAsync(request.ConversationId);

        // If no connectionId, create a no-op hub context so inference still works
        var effectiveConnectionId = connectionId ?? $"http-{Guid.NewGuid()}";

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMinutes(5));

        var response = await _inferenceService.RunInferenceAsync(
            conversation,
            request.Content,
            _hubContext,
            effectiveConnectionId,
            cts.Token);

        return Ok(response);
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  Health Controller
// ─────────────────────────────────────────────────────────────────────────────

[ApiController]
[Route("api/health")]
public class HealthController : ControllerBase
{
    private readonly IMcpToolClient _toolClient;

    public HealthController(IMcpToolClient toolClient) => _toolClient = toolClient;

    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var tools = await _toolClient.GetAvailableToolsAsync();
        return Ok(new
        {
            Status = "healthy",
            Timestamp = DateTime.UtcNow,
            McpToolsAvailable = tools.Count,
            McpTools = tools.Select(t => t.Name)
        });
    }
}
