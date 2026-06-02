"""
MCP Tool Server — FastAPI
Exposes tools that the .NET backend calls during the LLM inference loop.
Each tool maps to a POST /tools/call request from the C# InferenceService.

Run with:  uvicorn main:app --reload --port 8000
"""

from __future__ import annotations

import asyncio
import json
import os
import time
from typing import Any

import httpx
from fastapi import FastAPI, HTTPException
from fastapi.middleware.cors import CORSMiddleware
from pydantic import BaseModel

app = FastAPI(
    title="MCP Tool Server",
    description="Tool execution server for AI chatbot backend",
    version="1.0.0",
)

app.add_middleware(
    CORSMiddleware,
    allow_origins=["http://localhost:5202", "http://localhost:7202"],
    allow_credentials=True,
    allow_methods=["*"],
    allow_headers=["*"],
)

# ─── Pydantic Models ───────────────────────────────────────────────────────────

class ToolCallRequest(BaseModel):
    tool_name: str
    input: dict[str, Any]


class ToolCallResponse(BaseModel):
    success: bool
    result: Any = None
    error: str | None = None


class ToolDefinition(BaseModel):
    name: str
    description: str
    input_schema: dict[str, Any]


# ─── Tool Registry ─────────────────────────────────────────────────────────────

TOOL_DEFINITIONS: list[ToolDefinition] = [
    ToolDefinition(
        name="web_search",
        description="Search the web for current information.",
        input_schema={
            "type": "object",
            "properties": {
                "query": {"type": "string", "description": "The search query"}
            },
            "required": ["query"],
        },
    ),
    ToolDefinition(
        name="file_retrieval",
        description="Retrieve a file by name or path from the document store.",
        input_schema={
            "type": "object",
            "properties": {
                "file_path": {"type": "string", "description": "Path or name of the file"}
            },
            "required": ["file_path"],
        },
    ),
    ToolDefinition(
        name="data_lookup",
        description="Query structured data from a named dataset.",
        input_schema={
            "type": "object",
            "properties": {
                "dataset": {"type": "string", "description": "Dataset name"},
                "query": {"type": "string", "description": "Query or filter"},
            },
            "required": ["dataset", "query"],
        },
    ),
]

TOOL_MAP: dict[str, Any] = {}  # populated below


# ─── Tool Implementations ──────────────────────────────────────────────────────

async def tool_web_search(input: dict) -> dict:
    """
    Real implementation: call a search API (Brave, Serper, Tavily, etc.)
    Set SEARCH_API_KEY in your environment.
    Falls back to a mock result if no key is set.
    """
    query = input.get("query", "")
    api_key = os.getenv("SEARCH_API_KEY")

    if not api_key:
        # Mock response for development
        return {
            "query": query,
            "results": [
                {
                    "title": f"Mock result for: {query}",
                    "url": "https://example.com",
                    "snippet": f"This is a mock search result for '{query}'. Set SEARCH_API_KEY to use real search.",
                }
            ],
            "note": "Mock result — set SEARCH_API_KEY env var for real search",
        }

    # Example: Brave Search API
    async with httpx.AsyncClient() as client:
        response = await client.get(
            "https://api.search.brave.com/res/v1/web/search",
            params={"q": query, "count": 5},
            headers={"Accept": "application/json", "X-Subscription-Token": api_key},
            timeout=10.0,
        )
        response.raise_for_status()
        data = response.json()

    results = [
        {
            "title": r.get("title"),
            "url": r.get("url"),
            "snippet": r.get("description"),
        }
        for r in data.get("web", {}).get("results", [])
    ]

    return {"query": query, "results": results}


async def tool_file_retrieval(input: dict) -> dict:
    """
    Retrieve a file from a local directory or object storage.
    Set FILE_STORE_PATH to the directory containing files.
    """
    file_path = input.get("file_path", "")
    base_path = os.getenv("FILE_STORE_PATH", "./files")

    # Security: prevent path traversal
    import pathlib
    safe_base = pathlib.Path(base_path).resolve()
    requested = (safe_base / file_path).resolve()

    if not str(requested).startswith(str(safe_base)):
        return {"error": "Access denied: path traversal attempt detected"}

    if not requested.exists():
        return {"error": f"File not found: {file_path}", "searched_in": str(safe_base)}

    content = requested.read_text(encoding="utf-8")
    return {
        "file_path": file_path,
        "content": content,
        "size_bytes": requested.stat().st_size,
    }


async def tool_data_lookup(input: dict) -> dict:
    """
    Query a dataset. Extend this to connect to your actual data sources
    (PostgreSQL, MongoDB, REST APIs, etc.)
    """
    dataset = input.get("dataset", "")
    query = input.get("query", "")

    # Mock data store for development
    mock_datasets: dict[str, list[dict]] = {
        "users": [
            {"id": 1, "name": "Alice", "role": "admin"},
            {"id": 2, "name": "Bob", "role": "user"},
        ],
        "products": [
            {"id": 101, "name": "Widget A", "price": 29.99},
            {"id": 102, "name": "Widget B", "price": 49.99},
        ],
    }

    if dataset not in mock_datasets:
        return {
            "error": f"Dataset '{dataset}' not found",
            "available_datasets": list(mock_datasets.keys()),
        }

    # Simple filter: match any record where any value contains the query string
    rows = mock_datasets[dataset]
    filtered = [
        r for r in rows
        if any(query.lower() in str(v).lower() for v in r.values())
    ] or rows  # return all if no match

    return {"dataset": dataset, "query": query, "results": filtered, "count": len(filtered)}


# Register tools
TOOL_MAP = {
    "web_search": tool_web_search,
    "file_retrieval": tool_file_retrieval,
    "data_lookup": tool_data_lookup,
}


# ─── Routes ────────────────────────────────────────────────────────────────────

@app.get("/tools", response_model=list[ToolDefinition])
async def list_tools() -> list[ToolDefinition]:
    """Return all available tool definitions (used by C# backend on startup)."""
    return TOOL_DEFINITIONS


@app.post("/tools/call", response_model=ToolCallResponse)
async def call_tool(request: ToolCallRequest) -> ToolCallResponse:
    """Execute a tool by name with the provided input."""
    tool_fn = TOOL_MAP.get(request.tool_name)

    if tool_fn is None:
        raise HTTPException(
            status_code=404,
            detail=f"Tool '{request.tool_name}' not found. Available: {list(TOOL_MAP.keys())}",
        )

    try:
        result = await tool_fn(request.input)
        return ToolCallResponse(success=True, result=result)
    except Exception as e:
        return ToolCallResponse(success=False, error=str(e))


@app.get("/health")
async def health() -> dict:
    return {
        "status": "healthy",
        "tools_registered": len(TOOL_MAP),
        "tool_names": list(TOOL_MAP.keys()),
    }
