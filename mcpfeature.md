# Maswadda (`مَسْوَدَّة`) — 15 MCP Server Tools Catalog Powered by Idrak (Grouped by Level)

This catalog defines **15 distinct, non-overlapping Model Context Protocol (MCP) server tools** powered by **Idrak** (`Idrak.Mcp`, `Idrak.Text.Generation`, and `Idrak.Abstraction.Generation`) for **Maswadda**. By hosting `McpHost` over `stdio` or streamable `http` (`/mcp`) with `McpTools.ServerTools(IToolRegistry)` and `McpTools.ServerTools(IModelCatalog)`, Maswadda exposes its local models, spatial boards, multimodal cards, and sandboxed coding tools safely to external IDEs, CLI coding agents, and local scripts.

Every tool is distinct and organized into **4 implementation levels**, matching the progressive roadmap used in [aifeature.md](aifeature.md).

---

## Feature Tree Overview (Grouped by Level)

> Legend: `[✅]` Done & Verified · `[◐]` Partial / Foundation Port Implemented · `[ ]` Planned Roadmap

```text
Maswadda MCP Server Tools (Powered by Idrak.Mcp) — 15 Tools Total
│
├── Level 1: Core Inference & Built-In Registry Tools (4 Tools)
│   ├── [◐] L1.01  web_fetch — Allowlisted HTML-stripped web page reader via WebTools.Fetch & ToolRegistry
│   ├── [ ] L1.02  generate — Local ITextModel completion & beam-search MCP server tool via McpTools.GenerateTool
│   ├── [ ] L1.03  chat — Local IChatModel conversational & Think-mode MCP tool via McpTools.ChatTool
│   └── [ ] L1.04  embed — Ordered IEmbedder text-to-vector batch MCP server tool via McpTools.EmbedTool
│
├── Level 2: Spatial Scratchpad & Canvas Manipulation Tools (4 Tools)
│   ├── [ ] L2.01  maswadda_board_tree — Read folders, pinned boards, item positions, task flags & card metadata
│   ├── [ ] L2.02  maswadda_card_upsert — Create or update positioned cards (Code, Note, TreeView, TaskList, Links) safely
│   ├── [ ] L2.03  maswadda_graph_connect — Link cards with CanvasConnections, toggle task completion & arrange nodes
│   └── [ ] L2.04  maswadda_board_export — Export board topology as structured Markdown/JSON or high-DPI preview image
│
├── Level 3: Multimodal, Search & Telemetry MCP Tools (4 Tools)
│   ├── [◐] L3.01  maswadda_search_boards — Hybrid keyword + embedding search across boards with card navigation URIs
│   ├── [ ] L3.02  maswadda_media_ocr — On-demand VLM OCR extraction for Image & Pdf cards stored in the local vault
│   ├── [ ] L3.03  maswadda_audio_transcribe — Bilingual Arabic/English Whisper transcription for voice-note Audio cards
│   └── [ ] L3.04  maswadda_mcp_diagnostics — Live MCP session counts, p50/p99 latency histograms & refusal telemetry
│
└── Level 4: Coding Sandbox, Agent Spec & Access Governance Tools (3 Tools)
    ├── [ ] L4.01  maswadda_repo_command — Allowlisted workspace & read-only git inspection scoped to FolderShortcut cards
    ├── [ ] L4.02  maswadda_pad_to_spec — Compile mixed Text/Image/Audio mind-map cards into an agent-ready coding spec
    └── [ ] L4.03  maswadda_session_guard — Bearer auth, loopback/remote policy, idle eviction & multi-server prefix routing
```

---

## Level 1: Core Inference & Built-In Registry Tools (4 Tools)

*Standard Idrak built-in and `IModelCatalog` tools served directly through `ToolRegistry` validation and `McpTools.ServerTools(...)`.*

1. **[◐] [L1.01] `web_fetch` — Allowlisted Web Page Reader Tool**
   - **Idrak Capability:** `Idrak.Text.Generation.WebTools.Fetch(HttpClient, Func<Uri, bool>, int)` wrapped in `ToolRegistry` (`IdrakMcpToolHubService`).
   - **How It Works in Maswadda:** Currently registered in Maswadda's internal `ToolRegistry` for outbound web research (`web_fetch`), stripping `<script>`/`<style>` blocks and HTML tags up to a configurable character cap for absolute `http`/`https` URLs approved by the allowlist. Completing server exposure publishes the same validated tool to external MCP clients via `McpTools.ServerTools(IToolRegistry)`.

2. **[ ] [L1.02] `generate` — Local Text & Continuation MCP Server Tool**
   - **Idrak Capability:** `McpTools.GenerateTool` via `McpTools.ModelTools(IModelCatalog)` backed by `ITextModel` (`prompt`, optional `model`, `max_tokens`, `temperature`, `seed`, `num_beams`, `length_penalty`).
   - **How It Works in Maswadda:** Exposes Maswadda's already-loaded local `ITextModel` instances (including tiny FIM or seq2seq models) to external tools or scripts over MCP so they share one warm in-memory catalog without spawning duplicate GPU model processes.

3. **[ ] [L1.03] `chat` — Conversational & Reasoning MCP Server Tool**
   - **Idrak Capability:** `McpTools.ChatTool` via `McpTools.ModelTools(IModelCatalog)` backed by `IChatModel` (`messages` array of `{role, content}`, optional `think`, `model`, generation options).
   - **How It Works in Maswadda:** Enables local CLI scripts or editor extensions to send multi-turn Arabic/English conversations (with optional `think` reasoning traces) through Maswadda's loaded `IChatModel` queue and generation defaults.

4. **[ ] [L1.04] `embed` — Batch Text Embedding MCP Server Tool**
   - **Idrak Capability:** `McpTools.EmbedTool` via `McpTools.ModelTools(IModelCatalog)` backed by `IEmbedder` (`input` string list returning `{"embeddings": [[...], ...]}` in input order).
   - **How It Works in Maswadda:** Lets companion utilities reuse Maswadda's loaded local embedding model over `/mcp` or `stdio` to vectorize external snippets or match them against Maswadda board embeddings consistently.

---

## Level 2: Spatial Scratchpad & Canvas Manipulation Tools (4 Tools)

*Domain tools built with `Tool.Create(...)` and marshaled safely onto the WPF UI thread through Maswadda's delivery bus and SQLite persistence layer.*

5. **[ ] [L2.01] `maswadda_board_tree` — Boards, Folders & Canvas Snapshot Tool**
   - **Idrak Capability:** `Idrak.Abstraction.Generation.Tool.Create(...)` served through `McpTools.ServerTools(IToolRegistry)` on `McpHost`.
   - **How It Works in Maswadda:** Returns a compact JSON hierarchy of `BoardFolder` groups, pinned/ordered `Board` entries, and an inspected board's `CanvasItem` nodes (ID, title, card type, X/Y coordinates, dimensions, `IsTask`/completion status, and `CanvasConnection` edges) so an MCP client understands spatial layout before acting.

6. **[ ] [L2.02] `maswadda_card_upsert` — Spatial Card Creator & Styler Tool**
   - **Idrak Capability:** `Tool.Create(...)` with strict JSON schema validation inside `ToolRegistry` (bad payloads return `isError: true` cleanly).
   - **How It Works in Maswadda:** Allows an external agent to drop or update `Note`, `Code` (with language tag), `BulletList`, `TreeView`, `TaskList`, `Link`, `EmbedBrowser`, `FolderShortcut`, `AppShortcut`, or `BoardPortal` cards onto a board, placing them at requested coordinates, applying accent/background colors, fold state, and RTL/LTR direction via the UI delivery bus without touching UI objects off-thread.

7. **[ ] [L2.03] `maswadda_graph_connect` — Mind-Map Edge & Task Mutator Tool**
   - **Idrak Capability:** `Tool.Create(...)` exposed via `McpTools.ServerTools(IToolRegistry)`.
   - **How It Works in Maswadda:** Creates or removes directional `CanvasConnection` links between existing `CanvasItem` IDs, toggles `IsTask` / completed status so the board task counter updates live, or repositions connected child cards without duplicating card content.

8. **[ ] [L2.04] `maswadda_board_export` — Topological Markdown & Snapshot Exporter Tool**
   - **Idrak Capability:** `Tool.Create(...)` exposed over `McpHost` (`stdio` or streamable `http`).
   - **How It Works in Maswadda:** Serializes an entire `Board` (or selected sub-graph) into topologically ordered Markdown outlines or renders a board PNG snapshot for MCP clients that need human-readable documentation or visual layout review.

---

## Level 3: Multimodal, Search & Telemetry MCP Tools (4 Tools)

*Connects Maswadda's search index, vault media pipelines, and `Idrak.Mcp` diagnostic instrumentation to MCP clients.*

9. **[◐] [L3.01] `maswadda_search_boards` — Hybrid Cross-Board Search & Deep-Link Tool**
   - **Idrak Capability:** `Tool.Create(...)` inside `ToolRegistry` paired with Idrak vector/search foundations.
   - **How It Works in Maswadda:** Maswadda already implements cross-board card/title search foundations (`[◐]`); this tool wraps that search (and planned BM25 + vector RRF ranking) so external MCP clients can search notes, code, and media captions across all boards and receive matching excerpts plus card IDs to focus inside Maswadda.

10. **[ ] [L3.02] `maswadda_media_ocr` — VLM Image & PDF Document Extractor Tool**
    - **Idrak Capability:** `Tool.Create(...)` registered in `ToolRegistry` and invoked via `McpTools.ServerTools(IToolRegistry)` with automatic cancellation propagation.
    - **How It Works in Maswadda:** Accepts a `CanvasItem` ID referencing an `Image` or `Pdf` file in Maswadda's vault and runs Idrak's VLM/OCR extraction service, returning clean bilingual Arabic/English text, tables, or UI breakdown to the requesting MCP client while reporting progress in Maswadda's operation bar.

11. **[ ] [L3.03] `maswadda_audio_transcribe` — Bilingual Whisper Voice-Note Transcriber Tool**
    - **Idrak Capability:** `Tool.Create(...)` with request cancellation tokens handled safely by `McpTools.ServerTools(...)` (`ToolCallCancelled` telemetry on client abort).
    - **How It Works in Maswadda:** Targets any recorded `Audio` voice-note card on a board, runs Maswadda's Idrak Whisper pipeline with Arabic/English language detection, and returns timestamped transcript text ready for downstream summarization or action-item extraction.

12. **[ ] [L3.04] `maswadda_mcp_diagnostics` — Live MCP Telemetry & Transport Probe Tool**
    - **Idrak Capability:** `Idrak.Mcp.McpTelemetry` (`TelemetryLevel.Mcp`, `McpEvent`, `McpEventKind`, `McpServerOptions.Filters.Request.CallToolFilters`) and `Idrak.Mcp.Diagnostics.McpProbe` (fixed-memory log-scale `Histogram` for p50/p99 latency, errors, cancellations, bytes in/out, active sessions, and refusals).
    - **How It Works in Maswadda:** Exposes a read-only self-diagnostics tool so users or debugging scripts can inspect real-time MCP throughput, error rates, refusal status codes, and per-tool p50/p99 latencies directly from Maswadda's telemetry hooks and `IMcpListener` state.

---

## Level 4: Coding Sandbox, Agent Spec & Access Governance Tools (3 Tools)

*High-trust orchestration tools combining Idrak's sandboxed coding rules, multimodal board compilation, and `McpHost` security controls.*

13. **[ ] [L4.01] `maswadda_repo_command` — Sandboxed Workspace & Read-Only Git Tool**
    - **Idrak Capability:** `Idrak.Text.Generation.CodingToolOptions` (`Commands` / `IDRAK_AGENT_COMMANDS`, read-only `GitSubcommands` `status`/`diff`/`log`/`show`/`ls-files`/`grep`/`blame`, `GitRefusedOptions`, `GitArguments`, `CommandTimeout`, `MaxOutputCharacters`).
    - **How It Works in Maswadda:** Binds strictly to the root directory of a pinned `FolderShortcut` card on the active board and executes only allowlisted build/test commands or safe read-only `git` subcommands under `CodingToolOptions` output truncation and timeout limits, attaching verified results back to the board.

14. **[ ] [L4.02] `maswadda_pad_to_spec` — Multimodal Pad-to-Coding-Spec Compiler Tool**
    - **Idrak Capability:** Composes `Tool.Create(...)` in `ToolRegistry` over `ITextModel` / `IChatModel` (`McpTools`) with Idrak multimodal pipelines.
    - **How It Works in Maswadda:** Takes an entire `Board` (or connected subgraph of `Image` sketches, `Audio` voice notes, `Code` cards, `TaskList` items, and `Note` cards), runs missing OCR/transcription steps, synthesizes requirements and acceptance criteria, and returns a clean, structured coding agent prompt over MCP.

15. **[ ] [L4.03] `maswadda_session_guard` — Host Security, Transport & Server Federation Tool**
    - **Idrak Capability:** `Idrak.Mcp.McpHost`, `McpHostOptions` (`IDRAK_MCP_ADDRESS`, `IDRAK_MCP_TOKEN`, `Path = "/mcp"`, `RequireToken`, `AllowRemote`, `SessionIdleTimeout`, `MaxSessions`, `ReplaceIdleSessions`, `MaxRequestBytes`), `IMcpListener`, and `McpToolSource.ListToolsAsync(prefix)`.
    - **How It Works in Maswadda:** Manages Maswadda's `McpHost` lifecycle and federation rules: rotates bearer tokens, enforces loopback-only binding by default, exposes active `http://127.0.0.1:PORT/mcp` or `stdio` endpoint configs for VS Code/CLI setup, and inspects prefixed remote `McpToolSource` bridges (`ConnectStdioAsync` / `ConnectHttpAsync`) cleanly without tool-name collisions.
