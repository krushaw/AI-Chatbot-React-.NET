# ChatBackend

Production-grade AI chatbot backend — .NET 9 + SignalR + Claude API + MCP tool server.

## Architecture

```
React Frontend
     │
     │  SignalR (WebSocket)
     ▼
.NET 9 ChatHub  ──── ConversationService ──── Redis
     │
     ▼
InferenceService
     │  Streaming + Tool Loop
     ▼
Claude API (claude-sonnet-4)
     │
     │  Tool calls (HTTP)
     ▼
FastAPI MCP Tool Server
  ├── web_search
  ├── file_retrieval
  └── data_lookup
```

## Quick Start

### Prerequisites
- .NET 9 SDK
- Python 3.12+
- Redis (or Docker)
- Anthropic API key

### 1. Set environment variables

```bash
export ANTHROPIC_API_KEY=sk-ant-...
export SEARCH_API_KEY=...        # Optional: Brave/Serper search key
```

### 2. Start Redis

```bash
docker run -d -p 6379:6379 redis:7-alpine
```

### 3. Start MCP Tool Server

```bash
cd McpToolServer
pip install -r requirements.txt
uvicorn main:app --reload --port 8000
```

### 4. Start .NET Backend

```bash
cd ChatBackend
dotnet restore
dotnet run
```

Backend runs at `http://localhost:5202`.
Swagger UI at `http://localhost:5202/swagger`.

### Docker Compose (all services)

```bash
ANTHROPIC_API_KEY=sk-ant-... docker compose up --build
```

---

## Key Files

| File | Purpose |
|---|---|
| `ChatBackend/Program.cs` | DI wiring, middleware pipeline |
| `ChatBackend/Hubs/ChatHub.cs` | SignalR hub — real-time connection |
| `ChatBackend/Services/InferenceService.cs` | LLM streaming + tool loop |
| `ChatBackend/Services/ConversationService.cs` | Redis-backed conversation state |
| `ChatBackend/Services/McpToolClient.cs` | HTTP client to FastAPI |
| `ChatBackend/Controllers/Controllers.cs` | REST API endpoints |
| `ChatBackend/Models/Models.cs` | All domain models + DTOs |
| `McpToolServer/main.py` | FastAPI tool server |

---

## SignalR Events (Frontend Reference)

### Client → Server
| Method | Payload | Description |
|---|---|---|
| `SendMessage` | `{ conversationId?, content, stream }` | Send a user message |
| `JoinConversation` | `conversationId` | Subscribe to conversation events |

### Server → Client
| Event | Payload | Description |
|---|---|---|
| `StreamToken` | `{ conversationId, messageId, token }` | One token from the LLM |
| `ToolCallStart` | `{ conversationId, toolCallId, toolName, input }` | Tool invocation began |
| `ToolCallComplete` | `{ conversationId, toolCallId, toolName, success, durationMs }` | Tool finished |
| `StreamComplete` | `{ conversationId, messageId, tokenUsage, toolCallsUsed }` | Full response done |
| `StreamError` | `{ conversationId, error }` | Something went wrong |

---

## REST API

| Method | Endpoint | Description |
|---|---|---|
| POST | `/api/conversations` | Create new conversation |
| GET | `/api/conversations/{id}` | Get conversation history |
| DELETE | `/api/conversations/{id}` | Delete conversation |
| POST | `/api/messages` | Send message (non-streaming REST fallback) |
| GET | `/api/health` | Health check + tool server status |

---

## Adding Tools

1. Add tool implementation to `McpToolServer/main.py`:
```python
async def tool_my_tool(input: dict) -> dict:
    # your logic here
    return {"result": ...}

TOOL_MAP["my_tool"] = tool_my_tool
```

2. Add tool definition to `TOOL_DEFINITIONS` in `main.py`.

3. The .NET backend fetches tool definitions dynamically — no C# changes needed.
