using System.Text.Json;
using ChatBackend.Models;
using Microsoft.Extensions.Caching.Distributed;

namespace ChatBackend.Services;

public interface IConversationService
{
    Task<Conversation> GetOrCreateAsync(string? conversationId);
    Task<Conversation?> GetAsync(string conversationId);
    Task SaveAsync(Conversation conversation);
    Task DeleteAsync(string conversationId);
    Task AddMessageAsync(string conversationId, ConversationMessage message);
}

public class ConversationService : IConversationService
{
    private readonly IDistributedCache _cache;
    private readonly IConfiguration _config;
    private readonly ILogger<ConversationService> _logger;

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public ConversationService(
        IDistributedCache cache,
        IConfiguration config,
        ILogger<ConversationService> logger)
    {
        _cache = cache;
        _config = config;
        _logger = logger;
    }

    public async Task<Conversation> GetOrCreateAsync(string? conversationId)
    {
        if (!string.IsNullOrEmpty(conversationId))
        {
            var existing = await GetAsync(conversationId);
            if (existing != null) return existing;
        }

        var conversation = new Conversation();
        await SaveAsync(conversation);
        _logger.LogInformation("Created new conversation: {Id}", conversation.Id);
        return conversation;
    }

    public async Task<Conversation?> GetAsync(string conversationId)
    {
        var key = CacheKey(conversationId);
        var json = await _cache.GetStringAsync(key);

        if (json == null) return null;

        return JsonSerializer.Deserialize<Conversation>(json, _jsonOptions);
    }

    public async Task SaveAsync(Conversation conversation)
    {
        conversation.UpdatedAt = DateTime.UtcNow;
        conversation.Metadata.MessageCount = conversation.Messages.Count;

        var ttlMinutes = _config.GetValue<int>("Redis:ConversationTtlMinutes", 60);
        var options = new DistributedCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromMinutes(ttlMinutes)
        };

        var json = JsonSerializer.Serialize(conversation, _jsonOptions);
        await _cache.SetStringAsync(CacheKey(conversation.Id), json, options);
    }

    public async Task DeleteAsync(string conversationId)
    {
        await _cache.RemoveAsync(CacheKey(conversationId));
        _logger.LogInformation("Deleted conversation: {Id}", conversationId);
    }

    public async Task AddMessageAsync(string conversationId, ConversationMessage message)
    {
        var conversation = await GetAsync(conversationId)
            ?? throw new InvalidOperationException($"Conversation {conversationId} not found");

        conversation.Messages.Add(message);
        await SaveAsync(conversation);
    }

    private static string CacheKey(string id) => $"conversation:{id}";
}
