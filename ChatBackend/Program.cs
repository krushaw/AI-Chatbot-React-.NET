using Anthropic;
using ChatBackend.Hubs;
using ChatBackend.Services;

var builder = WebApplication.CreateBuilder(args);
var config  = builder.Configuration;

// ── Anthropic Client ──────────────────────────────────────────────────────────
// AnthropicClient() with no args reads ANTHROPIC_API_KEY from env automatically.
// Passing the key explicitly via the object initializer is also supported.
var apiKey = config["Anthropic:ApiKey"]
    ?? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");

builder.Services.AddSingleton(
    apiKey is { Length: > 0 }
        ? new AnthropicClient { ApiKey = apiKey }
        : new AnthropicClient());          // falls back to ANTHROPIC_API_KEY env var

// ── Redis ─────────────────────────────────────────────────────────────────────
builder.Services.AddStackExchangeRedisCache(options =>
{
    options.Configuration  = config["Redis:ConnectionString"] ?? "localhost:6379";
    options.InstanceName   = "chatbackend:";
});

// ── MCP Tool Server HTTP Client ───────────────────────────────────────────────
var mcpBaseUrl = config["McpToolServer:BaseUrl"] ?? "http://localhost:8000";
var mcpTimeout = config.GetValue<int>("McpToolServer:TimeoutSeconds", 30);

builder.Services.AddHttpClient<IMcpToolClient, McpToolClient>(client =>
{
    client.BaseAddress = new Uri(mcpBaseUrl);
    client.Timeout     = TimeSpan.FromSeconds(mcpTimeout);
    client.DefaultRequestHeaders.Add("Accept", "application/json");
});

// ── Application Services ──────────────────────────────────────────────────────
builder.Services.AddScoped<IConversationService, ConversationService>();
builder.Services.AddScoped<IInferenceService, InferenceService>();

// ── SignalR ───────────────────────────────────────────────────────────────────
builder.Services.AddSignalR(options =>
{
    options.EnableDetailedErrors    = builder.Environment.IsDevelopment();
    options.ClientTimeoutInterval   = TimeSpan.FromMinutes(10);
    options.KeepAliveInterval       = TimeSpan.FromSeconds(15);
    options.MaximumReceiveMessageSize = 64 * 1024;
});

// ── CORS ──────────────────────────────────────────────────────────────────────
var allowedOrigins = config.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:5173"];

builder.Services.AddCors(options =>
    options.AddDefaultPolicy(policy =>
        policy.WithOrigins(allowedOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials()));

// ── Controllers + Swagger ─────────────────────────────────────────────────────
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
    c.SwaggerDoc("v1", new() { Title = "ChatBackend API", Version = "v1" }));

builder.Logging.AddConsole();

// ─────────────────────────────────────────────────────────────────────────────
var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "ChatBackend v1"));
}

app.UseHttpsRedirection();
app.UseCors();
app.MapControllers();
app.MapHub<ChatHub>("/hubs/chat");
app.MapGet("/", () => Results.Ok(new { service = "ChatBackend", version = "1.0.0" }));

app.Run();
