# Maswadda (`مَسْوَدَّة`) — Phase 2 Idrak AI Roadmap

All Phase 2 AI features plug into `Maswadda.Application.Ports` without altering `Maswadda.Domain`, SQLite persistence, or WPF canvas interactions, targeting **`Idrak` (`main` branch)**.

## Planned Idrak Integrations

1. **Fill-in-the-Middle (FIM) Code Scratch Completion** (`IFillInTheMiddlePort` -> `Idrak.Abstraction.Generation.FillInMiddleFormats` + `Idrak.Text`)
   - Tiny FIM models autocomplete or scaffold scratch code inside Text/Code cards using prefix + suffix context.
2. **Arabic-Tuned Tiny Whisper Voice Transcription** (`IAudioTranscriptionPort` -> `Idrak.Audio.Plugins` Whisper)
   - Converts recorded `.wav` voice notes into searchable Arabic/English text underneath the card, tuned for clear Arabic recognition.
3. **Built-In VLM Plugin OCR (Gemma 3 / Qwen 2.5-VL)** (`IVisionOcrPort` -> `Idrak.Vision.Plugins` + `Idrak.Data` PDF)
   - Extracts Arabic/English text and structured captions from pasted screenshots, images, and PDF pages.
4. **Smart Bullet Suggestions Box** (`IBulletSuggestionPort` -> `Idrak.Text`)
   - Enter a card/list title and auto-populate suggested bullet items underneath.
5. **MCP Web Search, Filter & Summarize** (`IMcpToolHubPort` -> `Idrak.Mcp`)
   - Run a web query through an MCP server, filter relevant snippets, and drop a summarized card onto the active scratchpad.
6. **In-App Model Fetcher (`Idrak.Data`)** (`IIdrakModelCatalogPort` -> `Idrak.Data` Hugging Face / GGUF / `.ikm` downloader)
   - Fetch tiny Whisper, FIM, Gemma3/Qwen2.5-VL, chat, and coding models directly from Settings -> AI & Idrak.
7. **Scratchpad-to-Coding-Idea Pipeline** (`IScratchpadToCodePipeline`)
   - Multi-step pipeline over selected canvas items:
     1. OCR selected images -> text (`Gemma3` / `Qwen2.5-VL`)
     2. Transcribe selected voice notes -> text (`Whisper` Arabic)
     3. Summarize all collected ideas into a structured bullet list
     4. Pass the bullet list to a Qwen Coder / coding LLM -> emit either **copyable starter code** or a **structured prompt for your coding agent**.
8. **Extensible MCP Tool Hub (`Idrak.Mcp`)** (`IMcpToolHubPort`)
   - Connect and invoke tools from configured MCP servers directly from the canvas or command bar.
9. **Local RAG & Semantic Mind-Map Auto-Linking** (`ISemanticSearchPort` + `IAiTextAssistant` + `Idrak.Gpu`)
   - Auto-connect semantically related cards and answer questions across boards with clickable source citations.
10. **Read-Aloud Audio Synthesis (`Idrak.Audio`)**
    - Turn synthesized notes or long text cards into playable `Audio` cards on the canvas.
