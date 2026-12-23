# Maswadda (`مَسْوَدَّة`) — 100 Local AI Feature Ideas Powered by Idrak

This catalog maps **100 concrete, high-value AI features** from the local **Idrak** (`D:\Projects\Idrak\test-output\worktrees\maswadda-main`) pure-.NET 10 deep-learning stack directly onto **Maswadda**'s spatial scratchpad architecture:

- **Maswadda Primitives:** `Board` (pan/zoom `ViewportState`, `IsGridSnapEnabled`), `CanvasItem` (`Text`, `Image`, `Audio`, `Video`, `Pdf`, `File`, `Link` with `Bounds`, `AccentColor`, `BackgroundColor`, `FlowDirection` RTL/LTR), `CanvasConnection` (labeled mind-map edges), `SpatialCanvasControl` (marquee selection, contextual bar, drag-and-drop), `QuickPreviewDrawer`, `AiWorkbenchDrawer`, `SettingsDrawer`, `LocalVaultStorageService`, and `Maswadda.Application.Ports`.
- **Idrak Capabilities Inspected:** `Idrak`, `Idrak.Abstraction`, `Idrak.Text`, `Idrak.Text.Plugins`, `Idrak.Vision`, `Idrak.Vision.Plugins`, `Idrak.Audio`, `Idrak.Audio.Plugins`, `Idrak.Imaging`, `Idrak.Data`, `Idrak.Mcp`, `Idrak.Gpu`, `Idrak.Reinforcement`, `Idrak.Reinforcement.Plugins`, `Idrak.AspNetCore`, `Idrak.Onnx.Runtime`, `Idrak.Cluster`, and `Idrak.Network`.

---

## 1. Text Generation, FIM & Structured Reasoning (`Idrak.Text`, `Idrak.Text.Plugins`, `Idrak.Generation`)

1. **Mind-Map-Aware Fill-in-the-Middle (FIM) Inline Card Autocomplete**
   - **Idrak Capability:** `Idrak.Abstraction.Generation.FillInMiddleFormats`, `FillInMiddleContext`, `FillInMiddleSnippet`, and `TextGenerator.KeepCache`.
   - **How It Works in Maswadda:** While typing inside a `Text` code/note card, Maswadda passes the text before and after the caret as `Prefix`/`Suffix` and injects text from directly connected `CanvasConnection` neighbor cards as `FillInMiddleSnippet` repository context, reusing the KV cache across keystrokes (`KeepCache`) for instant inline ghost-text suggestions.

2. **Speculative-Decoding "Turbo Scratch" Autocomplete**
   - **Idrak Capability:** `Idrak.Generation.TextGenerator.Speculative` (`StartDraft`, `GenerationOptions.Draft`) with a tiny draft model (e.g., Qwen2.5 0.5B) verifying against a larger model (7B/14B).
   - **How It Works in Maswadda:** Pressing `Tab` or `Ctrl+Space` inside a `Text` card triggers speculative token drafting so multi-line boilerplate, meeting recaps, or C#/Python snippets stream onto the card 2–3x faster on local GPUs without freezing the WPF UI thread.

3. **Prompt-to-Spatial-Mind-Map Graph Generator**
   - **Idrak Capability:** `Idrak.Text.Generation.ChatJson` + `Idrak.Text.LenientJsonRepair` (`JsonRepairs.Lenient`).
   - **How It Works in Maswadda:** User types a topic in the command bar or `AiWorkbenchDrawer`; Idrak generates a strict JSON node-and-edge schema (repaired automatically if truncated), which Maswadda materializes as positioned `CanvasItemType.Text` cards arranged radially/hierarchically with labeled `CanvasConnection` edges.

4. **Collapsible "Reasoning Trace" Child Cards (`Think` Mode)**
   - **Idrak Capability:** `Idrak.Abstraction.Generation.ChatRequest.Think` (`enable_thinking`) with Qwen3, DeepSeek (`Idrak.Text.Plugins.DeepSeek`), and Harmony (`Idrak.Text.Plugins.Harmony`) models.
   - **How It Works in Maswadda:** When running complex analysis across selected cards, Maswadda captures the model's reasoning trace separately from the final answer and optionally spawns a minimal (`IsMinimal = true`), muted-color child `Text` card linked via a dashed `CanvasConnection` ("Reasoning").

5. **Bilingual Arabic↔English Seq2Seq Card Translator & Title Condenser**
   - **Idrak Capability:** `Idrak.Text.Plugins.T5` (`T5Plugin`) + `Idrak.Generation.Seq2SeqGenerator` + `BeamSearch`.
   - **How It Works in Maswadda:** From the floating contextual bar on any `Text` card, one click translates Arabic notes to English (or vice versa) with automatic `FlowDirection` RTL/LTR flipping, or uses beam search to synthesize a crisp 4–6 word `CanvasItem.Title` from a messy pasted paragraph.

6. **Per-Board Hot-Swappable LoRA / DoRA Persona Adapters**
   - **Idrak Capability:** `Idrak.Models.PeftAdapters` (LoRA, DoRA, rsLoRA loaded or merged over a shared base model).
   - **How It Works in Maswadda:** Each `Board` stores a preferred adapter profile (e.g., "Software Architect", "Legal Reviewer", "Arabic Editor"). Switching boards swaps only lightweight PEFT adapter weights in VRAM without reloading the multi-gigabyte base checkpoint.

7. **Selection Token-Budget & Context Fit Pill**
   - **Idrak Capability:** `Idrak.Models.PretrainedModelAdvisor` + `BpeTokenizer` / `PretrainedTokenizers`.
   - **How It Works in Maswadda:** When marquee-selecting multiple cards on `SpatialCanvasControl`, a compact pill in the contextual toolbar calculates exact token count for the active model and warns before overflow, offering one-click "Summarize Excess Cards First".

8. **Writing-System & Script Drift Guard**
   - **Idrak Capability:** `Idrak.Text.Generation.ReplyScripts` + `Idrak.Models.Tokenizers.UnicodeScripts`.
   - **How It Works in Maswadda:** Prevents bilingual local LLMs from unexpectedly drifting into another script (e.g., replying in English or Han characters on an Arabic-only board) by detecting script mismatches and auto-retrying or constraining output cleanly.

9. **Branching Canvas Conversation Threads**
   - **Idrak Capability:** `Idrak.Text.Generation.Conversation` + `ChatGenerator` with KV-cache prefix reuse.
   - **How It Works in Maswadda:** Users draw `CanvasConnection` arrows from a `Text` card to two different follow-up prompt cards to fork a conversation spatially on the canvas; each branch preserves its ancestor card chain as `Conversation` history.

10. **Fuzzy Near-Duplicate Note Detector**
    - **Idrak Capability:** `Idrak.Text.SemiGlobalMatcher` (`TextMatchers`).
    - **How It Works in Maswadda:** Scans all `Text` cards on large boards for copy-pasted or slightly edited duplicates, highlighting pairs with a subtle badge and offering a side-by-side merge preview inside `QuickPreviewDrawer`.

11. **Semantic Card Color-Coding & Minimalism Auto-Tagger**
    - **Idrak Capability:** `Idrak.Text.Generation.ChatJson` + `Idrak.Text.Plugins.Qwen` / `Gemma` / `Llama`.
    - **How It Works in Maswadda:** Classifies selected unstyled cards into categories (Decision, Risk, Todo, Reference, Idea) and applies consistent `AccentColor`, `BackgroundColor`, and `CanvasConnection.Label` metadata across the board.

12. **One-Click Register & Format Transformer on Contextual Toolbar**
    - **Idrak Capability:** `Idrak.Text.ChatTemplates` (Jinja template engine) + `Idrak.Text.Generation.ChatGenerator`.
    - **How It Works in Maswadda:** Adds a quick rewrite menu directly on selected `Text` cards ("Formal Arabic", "Executive Bullets", "Markdown Table", "Action Checklist", "Clean Up Grammar") while preserving original card bounds and formatting.

---

## 2. Vision, VLM & Spatial OCR (`Idrak.Vision`, `Idrak.Vision.Plugins`)

13. **High-Res Whiteboard & Diagram Pan-and-Scan Exploder**
    - **Idrak Capability:** `Idrak.Vision.Plugins.Gemma.Gemma3Vision` + `Gemma3PanAndScan` + `Idrak.Text.Generation.ImageReader`.
    - **How It Works in Maswadda:** Drops a high-resolution photo of a physical whiteboard or architecture diagram as an `Image` card; Pan-and-Scan reads dense small handwriting across tiles and explodes each sticky/box into editable `Text` cards wired with `CanvasConnection` arrows matching the drawn topology.

14. **Visual Multi-Page PDF Spatial Unroller**
    - **Idrak Capability:** `Idrak.Vision.Plugins.Qwen.QwenVision` (`Qwen2.5-VL` / `Qwen2-VL`) + `QwenImageProcessor` + `Llava`.
    - **How It Works in Maswadda:** Right-click a `Pdf` card -> "Unroll Pages to Canvas": extracts structured Markdown, tables, figures, and Arabic/English text per page into a neat horizontal strip of linked cards without external Python/cloud OCR.

15. **Interactive Line-by-Line Arabic/Latin OCR Overlay**
    - **Idrak Capability:** `Idrak.Vision.ProjectionLineSegmenter` + `Idrak.Vision.ModelLineReader` + `Idrak.Vision.Plugins.Crnn.CrnnRecognizer`.
    - **How It Works in Maswadda:** Runs fast CTC line recognition on any dropped `Image` card and overlays subtle clickable line bounding boxes in `QuickPreviewDrawer`, letting users click a single line (including Arabic text) to copy or spawn a `Text` card.

16. **Foreground Sketch & Signature Isolator**
    - **Idrak Capability:** `Idrak.Vision.Foreground` + `ConnectedComponents` + `ContentFrame`.
    - **How It Works in Maswadda:** Extracts ink strokes, handwritten equations, or product cutouts from messy paper photos dropped as `Image` cards, removing shadowed backgrounds and framing the isolated foreground cleanly on the canvas.

17. **Object & UI Element Detector -> Spatial Sub-Cards**
    - **Idrak Capability:** `Idrak.Vision.ModelDetector` + `NonMaxSuppression` + `BoxMatching`.
    - **How It Works in Maswadda:** Detects distinct regions (charts, logos, buttons, people, tables) inside a large screenshot `Image` card and lets users click "Split Regions" to crop each detected bounding box into its own child `Image` card.

18. **Pixel-Accurate Subject Segmentation Masking**
    - **Idrak Capability:** `Idrak.Vision.ModelSegmenter` + `SegmentationMetrics`.
    - **How It Works in Maswadda:** Isolates a foreground object or diagram block from a cluttered screenshot card via pixel masks, saving the cutout back into `LocalVaultStorageService` as a crisp PNG card.

19. **Handwritten Grid & Symbol Batch Classifier**
    - **Idrak Capability:** `Idrak.Vision.RegionClassifier` + `ContentFrame.Extract` (zero-allocation batch framing into pooled spans).
    - **How It Works in Maswadda:** Lets users draw or paste a sheet of handwritten digits, checkboxes, flowchart shapes, or Arabic numerals and batch-classifies every connected component in milliseconds.

20. **Perspective Deskew & Sticky-Note Rectifier**
    - **Idrak Capability:** `Idrak.Vision.ImageWarp` + `Idrak.Imaging.ImageTransforms`.
    - **How It Works in Maswadda:** Automatically detects skewed phone photos of paper notes, whiteboards, or receipts dropped onto the board and warps them into flat, top-down rectangular `Image` cards ready for clean reading and OCR.

21. **Visual Similarity Auto-Grouper for Moodboards**
    - **Idrak Capability:** `Idrak.Vision.Layers.VisionTransformer` / `Idrak.Vision.Plugins.IdrakVision` image embeddings.
    - **How It Works in Maswadda:** Computes visual embeddings for all `Image` cards on a design/research board and clusters visually similar screenshots, UI references, or photos into spatial neighborhoods on `SpatialCanvasControl`.

22. **UI Screenshot-to-XAML / React / HTML Wireframe Converter**
    - **Idrak Capability:** `Idrak.Vision.Plugins.Qwen.QwenVision` + `Idrak.Text.Plugins.Qwen.Qwen3CoderToolCallParser`.
    - **How It Works in Maswadda:** Select a pasted UI mockup `Image` card and click "Generate UI Code" to drop a ready-to-paste `Text` card containing clean WPF XAML, HTML/Tailwind, or React matching the layout.

23. **Image-Driven Board Palette Harmony Picker**
    - **Idrak Capability:** `Idrak.Vision.ChannelStatistics`.
    - **How It Works in Maswadda:** Samples dominant and contrast-safe colors from an anchor `Image` card and applies matching `AccentColor` and `BackgroundColor` themes to connected `Text` cards for effortless visual organization.

24. **Math Equation & Table Photo-to-LaTeX / Markdown Extractor**
    - **Idrak Capability:** `Idrak.Vision.Plugins.Gemma.Gemma3Vision` / `QwenVision` + `Idrak.Vision.ContentFrame`.
    - **How It Works in Maswadda:** Converts photographed textbook formulas or printed financial tables dropped as `Image` cards into clean LaTeX or Markdown table `Text` cards linked to the source image.

---

## 3. Imaging, Typography, Arabic Shaping & Document Tools (`Idrak.Imaging`, `Idrak.Text.SyntheticPages`)

25. **Pure-.NET Vault Image Compactor & Optimizer**
    - **Idrak Capability:** `Idrak.Imaging.JpegCodec`, `JpegEncoder` (libjpeg-turbo-exact), and `PillowImageOps`.
    - **How It Works in Maswadda:** Compresses oversized pasted PNG/BMP screenshots in `LocalVaultStorageService` to compact high-quality JPEG or downscaled thumbnails without native binaries, keeping `.db` + vault folders lean.

26. **Non-Destructive Whiteboard & Document Enhancement Bar**
    - **Idrak Capability:** `Idrak.Imaging.PillowImageOps.Filters` (sharpen, autocontrast, brightness, contrast, grayscale, blur).
    - **How It Works in Maswadda:** Adds quick image enhancement sliders inside `QuickPreviewDrawer` for `Image` cards (e.g., "Boost Whiteboard Ink", "Binarize Receipt") before running OCR or exporting.

27. **Skeuomorphic "Paper & Study Sheet" Board Exporter**
    - **Idrak Capability:** `Idrak.Imaging.PaperEffects` (lined, grid, sticky, dogear, sunfade, guilloche, photocopy, glare).
    - **How It Works in Maswadda:** Exports selected notes or flashcards as styled printable study sheets or aged archive mockups with realistic ruled/grid backgrounds and margins.

28. **Scan Artifact Cleanup & Contrast Normalization**
    - **Idrak Capability:** `Idrak.Imaging.ScanTransforms` + `PaperTransforms` + `ImagePreprocessor`.
    - **How It Works in Maswadda:** Normalizes uneven camera lighting, desk shadows, and paper grain on photographed documents dropped onto Maswadda so dark text reads crisply in both Light and Dark/Dracula themes.

29. **Exact Arabic/Bidi High-DPI Board Rasterizer**
    - **Idrak Capability:** `Idrak.Imaging.TextLayout`, `ArabicShaper`, `ArabicPresentationForms`, `Bidi` (UAX #9 compliant), `OpenTypeShaper`, and `FontMapping`.
    - **How It Works in Maswadda:** Renders entire mixed Arabic/English boards—with exact ligatures, diacritics, and bidirectional wrapping—into crisp raster images directly in pure C# for headless/CLI export or thumbnailing.

30. **Mind-Map Vector-to-Bitmap Diagram Renderer**
    - **Idrak Capability:** `Idrak.Imaging.ShapesLayout` + `CoverageRasterizer` + `PenImplementations`.
    - **How It Works in Maswadda:** Converts selected `CanvasItem` boxes and curved `CanvasConnection` edges into anti-aliased publication-grade PNG diagrams for sharing outside Maswadda.

31. **Synthetic Arabic/English OCR Training Sheet Builder**
    - **Idrak Capability:** `Idrak.Text.SyntheticPages` + `Idrak.Imaging.PaperEffects` + `TextLayout`.
    - **How It Works in Maswadda:** Lets researchers turn text cards on a Maswadda board into labeled synthetic document pages (with ground-truth bounding boxes and scan effects) to train or evaluate custom `CrnnRecognizer` / VLM OCR models.

32. **Smart Aspect-Ratio Crop & Thumbnail Fitter**
    - **Idrak Capability:** `Idrak.Imaging.ImageTransforms` + `ImageFolderSource`.
    - **How It Works in Maswadda:** Automatically generates crisp, aspect-ratio-safe card previews and batch-resizes image clusters to uniform grid dimensions on `SpatialCanvasControl`.

---

## 4. Audio, Whisper STT, Live Dictation & Neural Voice (`Idrak.Audio`, `Idrak.Audio.Plugins`)

33. **Live Microphone-to-Canvas Streaming Dictation**
    - **Idrak Capability:** `Idrak.Audio.LiveTranscriber` (`LiveTranscriptionOptions.StepSeconds`, `SilenceSeconds`, `KeepUp`) + `Idrak.Audio.Capture.WinmmCapture` + `WhisperRecognizer`.
    - **How It Works in Maswadda:** Clicking "Live Dictate" on the canvas toolbar streams microphone audio in real time into a growing `Text` card; pausing for `SilenceSeconds` automatically commits the card and spawns the next connected thought card!

34. **One-Click RNNoise & Audio Cleanup for Voice Notes**
    - **Idrak Capability:** `Idrak.Audio.Plugins.RnNoise.RnNoiseDenoiser` + `Idrak.Audio.AudioCleaning` (`CleaningProcessors`: high-pass filter, silence trim, peak normalize, `Dynamics`, `Repair`).
    - **How It Works in Maswadda:** Adds a "Clean Audio" action on any `Audio` card (replacing background fan/traffic noise and clipping in-place or as a linked cleaned clip in `LocalVaultStorageService`).

35. **Silence-Based Long Recording Splitter**
    - **Idrak Capability:** `Idrak.Audio.AudioSplitting` (`silence` and `seconds` splitters).
    - **How It Works in Maswadda:** Drops a 45-minute lecture or interview `.wav`/`.mp3` onto Maswadda and slices it at natural pauses into a sequence of bite-sized, auto-transcribed, linked `Audio` cards.

36. **Timestamped Bilingual Arabic/English Whisper Scrubber**
    - **Idrak Capability:** `Idrak.Audio.Plugins.Whisper.WhisperRecognizer` (matching transformers encoder/logits and exact timestamp token IDs).
    - **How It Works in Maswadda:** Transcribes `Audio` cards with per-segment timestamps synced to Maswadda's `AudioSpectrumBuilder` waveform—clicking any sentence in the transcript seeks playback directly to that millisecond.

37. **Automatic `.srt` / `.vtt` Subtitle Card Generator**
    - **Idrak Capability:** `Idrak.Audio.Subtitles` (`Subtitles.Srt`, `Subtitles.Vtt`).
    - **How It Works in Maswadda:** Right-click any `Video` or `Audio` card -> "Generate Subtitles" to attach a downloadable `.srt`/`.vtt` `File` card and preview synced captions inside `QuickPreviewDrawer`.

38. **Read-Aloud Arabic & English Neural TTS Cards**
    - **Idrak Capability:** `Idrak.Audio.Plugins.Vits.VitsSynthesizer` + `UromanArabicRomanizer` + `Idrak.Audio.Plugins.EspeakNg.EspeakNgPhonemizer` + `WinmmPlayback` / `WavEncoder` / `Mp3Encoder`.
    - **How It Works in Maswadda:** Turns any selected `Text` card or summary cluster (Arabic or English) into a playable `Audio` card on the canvas or streams audio directly via `WinmmPlayback` for hands-free review.

39. **Personal Voice Cloning & Tone-Color Readback**
    - **Idrak Capability:** `Idrak.Audio.Plugins.OpenVoice` (`OpenVoiceConverter`, `OpenVoiceReferenceEncoder`) + `VoicedSynthesizer` + `FolderVoiceStore`.
    - **How It Works in Maswadda:** Users record or select a short `Audio` card of their own voice, register it in `FolderVoiceStore`, and hear any board note read back in their own tone color.

40. **Direct Audio-in-Chat Multimodal Reasoning**
    - **Idrak Capability:** `Idrak.Audio.ChatAudioParts` (`ISoftPartSource` with cached `IFeatureCache` log-mel features) + `Idrak.Audio.Plugins.IdrakAudio` (`IdrakAudioLanguageFamily`).
    - **How It Works in Maswadda:** Select an `Audio` card + type a prompt in `AiWorkbenchDrawer` to ask questions directly about spoken tone, hesitation, or nuance without discarding acoustic context through text-only transcription.

41. **Forced Word-Level Audio-to-Text Highlighter**
    - **Idrak Capability:** `Idrak.Audio.SpeechAlignments` + `CtcAlignment`.
    - **How It Works in Maswadda:** Aligns an existing `Text` script card with a recorded `Audio` narration card so words highlight in real time as the voice note plays—ideal for language learning or presentation rehearsal boards.

42. **Zero-Dependency FLAC / MP3 / WAV Transcoder & Resampler**
    - **Idrak Capability:** `Idrak.Audio.FlacCodec`, `Mp3Codec`, `Mp3Encoder`, `WavCodec`, `WavEncoder`, `Resampler`.
    - **How It Works in Maswadda:** Converts dropped `.flac` or `.mp3` files into uniform 16kHz mono PCM for Whisper or compact `.mp3` exports straight out of `LocalVaultStorageService` with zero FFmpeg dependency.

43. **Meeting Recording-to-Action-Map Generator**
    - **Idrak Capability:** `WhisperRecognizer` + `AudioSplitting` + `ChatJson`.
    - **How It Works in Maswadda:** Processes a multi-speaker meeting `Audio` card into a central topic card surrounded by separated "Decisions", "Action Items", and "Open Questions" `Text` cards linked to exact audio timestamps.

44. **Custom Speaker Voice Fine-Tuning Studio**
    - **Idrak Capability:** `Idrak.Audio.AdversarialSynthesisTrainer` + `SpeechTrainer` + `VitsTraining` (215x real-time VITS fine-tuning).
    - **How It Works in Maswadda:** Select 5–10 clean voice-note `Audio` cards + their transcript `Text` cards on a board and train a personalized local Arabic/English voice inside `FolderVoiceStore` with live progress in `NotificationCenterDrawer`.

---

## 5. Semantic Retrieval, Hybrid RAG & Spatial Knowledge Graphs (`Idrak.Text.Retrieval`, `Idrak.Abstraction.Retrieval`)

45. **Hybrid BM25 + Vector + Reciprocal Rank Fusion Board Search**
    - **Idrak Capability:** `Idrak.Text.Retrieval.RetrievalIndex` (`KeywordIndexes` BM25 + `TextEncoder` + `VectorIndex` merged via RRF).
    - **How It Works in Maswadda:** Upgrades Maswadda's board search bar so exact IDs/code symbols (BM25) and conceptual Arabic/English meanings (dense vectors) fuse cleanly to spotlight matching cards across all boards.

46. **Cross-Encoder Precision Reranker for Board Q&A**
    - **Idrak Capability:** `Idrak.Text.Retrieval.CrossEncoder` + `RagBuilder.Rerank`.
    - **How It Works in Maswadda:** Fetches top-25 candidate chunks across a giant 500-card board via fast vector/BM25 retrieval, then reranks with `CrossEncoder` to keep only the sharpest 5 passages for the local LLM.

47. **Citation-Backed Board Q&A with Click-to-Pan Navigation**
    - **Idrak Capability:** `Idrak.Text.Retrieval.Rag` (`Rag.For`, `RagPipeline.AskAsync`, `Citation` `[1]`, `[2]`).
    - **How It Works in Maswadda:** Answers questions in `AiWorkbenchDrawer` or drops an answer card containing clickable `[1]`, `[2]` badges that smoothly pan and zoom `SpatialCanvasControl` directly to each cited `CanvasItem`.

48. **Structure-Aware Chunking for Long PDF & File Cards**
    - **Idrak Capability:** `Idrak.Text.Retrieval.Chunking`.
    - **How It Works in Maswadda:** Splits massive `Pdf`, `File`, and scraped `Link` cards into overlapping semantic chunks tagged with their parent `CanvasItem.Id` and page/line offset so retrieval never loses provenance.

49. **Spatial Gravity Auto-Layout by Semantic Similarity**
    - **Idrak Capability:** `Idrak.Text.Retrieval.TextEncoder` / `IEmbedder` embeddings + cosine distance matrix.
    - **How It Works in Maswadda:** Clicking "Organize Board by Topic" repositions scattered sticky notes into clean, non-overlapping clusters on `SpatialCanvasControl` (respecting `Board.IsGridSnapEnabled`) based on semantic proximity.

50. **Semantic Mind-Map Link Suggester**
    - **Idrak Capability:** `Idrak.Abstraction.Retrieval.VectorIndex` + `CrossEncoder`.
    - **How It Works in Maswadda:** Analyzes unlinked cards and displays ghost dotted preview edges with suggested `CanvasConnection.Label`s ("Supports", "Contradicts", "Implements"); clicking a ghost edge commits the real `CanvasConnection`.

51. **"Find Contradictions & Knowledge Gaps" Board Auditor**
    - **Idrak Capability:** `RetrievalIndex` + `ChatGenerator`.
    - **How It Works in Maswadda:** Audits a research or spec board, surfacing conflicting statements across cards or isolated orphan clusters, and drops an "Audit Report" card linking directly to affected items.

52. **Cross-Board "Related Memory" Live Peek**
    - **Idrak Capability:** `Idrak.Abstraction.Retrieval.InMemoryVectorStore` / persisted board index.
    - **How It Works in Maswadda:** As the user edits a `Text` card on Board A, `QuickPreviewDrawer` subtly lists top-3 semantically related cards from Boards B and C with one-click "Import Copy" or "Link Reference".

53. **Redundant Card Consolidator (Edge-Preserving Merge)**
    - **Idrak Capability:** `VectorIndex` + `SemiGlobalMatcher` + `ChatGenerator`.
    - **How It Works in Maswadda:** Identifies overlapping notes on a crowded scratchpad, synthesizes a single clean merged `Text` card, and automatically rewires all incoming/outgoing `CanvasConnection` edges onto the merged card.

54. **Incremental Background Delta Indexer**
    - **Idrak Capability:** `Idrak.Abstraction.Retrieval.IEmbedder` + `RetrievalIndex`.
    - **How It Works in Maswadda:** Re-embeds only modified/created `CanvasItem` records whenever SQLite persists a change, keeping RAG search instant without re-indexing the entire vault.

---

## 6. MCP Tooling, Coding Agent & Developer Workflows (`Idrak.Mcp`, `Idrak.Text.Generation.CodingAgent`)

55. **Maswadda as a Local MCP Server for External IDEs**
    - **Idrak Capability:** `Idrak.Mcp.McpHost` (`HttpServerTransportKind` / `StdioServerTransportKind`) + `McpTools.ModelTools` (`generate`, `chat`, `embed`).
    - **How It Works in Maswadda:** Exposes Maswadda's loaded local models *and* custom board tools (`list_boards`, `read_canvas_items`, `drop_card`) over `/mcp` with bearer token auth so VS Code, Cursor, or Claude Desktop can read/write directly to your active scratchpad.

56. **MCP Client Hub with Live Transport Probe & Diagnostics**
    - **Idrak Capability:** `Idrak.Mcp.Diagnostics.McpProbe` + `McpTelemetry` + `ToolRegistry`.
    - **How It Works in Maswadda:** Adds a live health/latency indicator and schema tester in `SettingsDrawer` & `AiWorkbenchDrawer` for every configured external MCP server (web search, GitHub, SQLite, filesystem).

57. **Canvas-to-Codebase Autonomous `CodingAgent`**
    - **Idrak Capability:** `Idrak.Text.Generation.CodingAgent` + `CodingTools` + `CSharpLanguagePlugin` / `TypeScriptLanguagePlugin` / `PythonLanguagePlugin`.
    - **How It Works in Maswadda:** Users drop a project folder as a `File` card, wire architecture/spec `Text` and wireframe `Image` cards to it, and launch Idrak's `CodingAgent` (with step approval) to edit real files in that workspace.

58. **Sandboxed Build & Test Verification Card**
    - **Idrak Capability:** `Idrak.Text.Generation.ProcessCommandSandbox` + `CodingTools` allowlisted runners (`dotnet test`, `pytest`, `npm test`, read-only `git`).
    - **How It Works in Maswadda:** Displays a live status badge ("Tests Passing 14/14" or failure output) on a code card whenever edits are verified in the workspace sandbox.

59. **MCP Web Research -> Linked `Link` Card Cluster**
    - **Idrak Capability:** `Idrak.Mcp` client tools + `ChatJson`.
    - **How It Works in Maswadda:** Running a web query in `AiWorkbenchDrawer` spawns one synthesized summary `Text` card surrounded by individual `CanvasItemType.Link` source cards connected with citation edges.

60. **Universal Local Model Tool-Call Format Auto-Router**
    - **Idrak Capability:** `Idrak.Text.Plugins` tool-call parsers (`DeepSeekToolCallParser`, `HarmonyToolCallParser`, `MistralToolCallParser`, `Qwen3CoderToolCallParser`, `json`, `pythonic`).
    - **How It Works in Maswadda:** Automatically selects the matching tool-call parser for whichever GGUF/safetensors model the user loads, ensuring MCP tools and canvas actions work reliably across Llama, Qwen, Mistral, DeepSeek, and Gemma.

61. **Canvas-Native Extra Tools for `CodingAgent`**
    - **Idrak Capability:** `AgentOptions.ExtraTools` (`ITool`).
    - **How It Works in Maswadda:** Registers Maswadda-specific tools (`create_card`, `update_card_text`, `connect_cards`, `query_board`) alongside `CodingTools` so an agent solving a bug can visually document its findings right on the board.

62. **Replayable Agent Run Transcript Cards**
    - **Idrak Capability:** `Idrak.Text.ChatTranscript` + `CodingAgentRun`.
    - **How It Works in Maswadda:** Saves multi-round `CodingAgent` tool calls, file diffs, and terminal outputs as collapsible step cards on the canvas so developers can review or resume an agent session visually.

63. **Inline C# Syntax & Task Verification on Code Cards**
    - **Idrak Capability:** `Idrak.Text.Plugins.CSharp.CSharpSyntax` + `CSharpTaskFamilies`.
    - **How It Works in Maswadda:** Checks C# snippets sketched inside Maswadda `Text` cards for syntax validity and missing usings before copying to Visual Studio / VS Code.

64. **Shared Model Inference Pool via MCP `ServerTools`**
    - **Idrak Capability:** `Idrak.Mcp.McpTools.ServerTools(IModelCatalog)`.
    - **How It Works in Maswadda:** Lets background PowerShell/Python scripts on the user's machine call Maswadda's already-loaded Idrak model over MCP without loading a duplicate model copy into GPU VRAM.

---

## 7. Data Packages, Codebase Ingestion & Model Lifecycle (`Idrak.Data`, `Idrak.Models`, `Idrak.Data.Code`)

65. **Local Code Repository-to-Mind-Map Architecture Importer**
    - **Idrak Capability:** `Idrak.Data.Code.CodeExtractor` + `FileTextFamily`.
    - **How It Works in Maswadda:** Dropping a local `.sln` or repository folder onto `SpatialCanvasControl` walks non-binary source files safely and generates a navigable spatial map of key modules, classes, and summary cards.

66. **Drop-and-Inspect `.parquet`, `.jsonl`, `.csv`, `.tsv` Data Cards**
    - **Idrak Capability:** `Idrak.Data.Parquet.ParquetFile`, `DataFiles`, `TableSamples`.
    - **How It Works in Maswadda:** Dragging a `.parquet` or `.jsonl` dataset onto Maswadda creates a rich `File` card showing row counts, column schema, sample rows in `QuickPreviewDrawer`, and natural-language filtering via LLM.

67. **Hugging Face / GitHub / Kaggle / Zenodo Snippet Importer**
    - **Idrak Capability:** `Idrak.Data.Sources` & `DatasetSources` (`hf`, `github`, `kaggle`, `zenodo`, `http`).
    - **How It Works in Maswadda:** Paste a Hugging Face dataset URL, GitHub file link, or Kaggle reference into Quick Capture to pull real sample rows or README snippets directly as `Text`/`File` cards.

68. **Visual `DatasetRecipe` Pipeline Builder on Canvas**
    - **Idrak Capability:** `Idrak.Data.DatasetRecipe` (filter, map, shuffle, deduplicate, split, mix).
    - **How It Works in Maswadda:** ML practitioners wire `File` dataset cards to transformation cards (`Dedupe`, `Filter Arabic`, `80/20 Split`, `Mix 50/50`) with `CanvasConnection` arrows and run the recipe locally via `Idrak.Data`.

69. **GGUF / Safetensors / `.ikm` Checkpoint Inspector Card**
    - **Idrak Capability:** `Idrak.Models.GgufModel`, `SafeTensors`, `PyTorchCheckpoint`, `PretrainedModelAdvisor`, `ModelPackageReaderExtensions` (`.ikm`).
    - **How It Works in Maswadda:** Dropping any `.gguf`, `.safetensors`, or `.ikm` model file onto the canvas inspects its architecture, quantization (`Q4_K_M`, `IQ4_XS`, `MXFP4`), tensor shapes, and estimated VRAM usage without running arbitrary Python pickle code.

70. **In-App LoRA Merge & Int4/Int8 Quantizer Workbench**
    - **Idrak Capability:** `Idrak.Models.PeftAdapters` merge + `bfloat16`/`int8`/`int4` weight packing + `.ikm` packaging.
    - **How It Works in Maswadda:** Lets advanced users merge a tuned LoRA adapter into a base model or pack/quantize a local checkpoint into a single portable `.ikm` package from `AiWorkbenchDrawer`.

71. **Interactive BPE / SentencePiece Token Boundary Visualizer**
    - **Idrak Capability:** `Idrak.Models.BpeTokenizer`, `SentencePieceModel`, `WordPieceTokenizer`, `UnigramTokenizer`.
    - **How It Works in Maswadda:** Toggles a "Show Tokens" inspection mode in `QuickPreviewDrawer` that color-codes exact subword tokens and counts for Arabic/English text under the active model's tokenizer.

72. **Board-to-Fine-Tuning Dataset Exporter (`.jsonl` / `.parquet`)**
    - **Idrak Capability:** `Idrak.Data.ChatRows`, `AnnotationFiles`, `DataFiles`.
    - **How It Works in Maswadda:** Converts pairs of linked `Prompt` -> `Ideal Reply` (or `Image` -> `OCR Ground Truth`, `Audio` -> `Transcript`) cards on a Maswadda board into clean, validated ShareGPT/OpenAI `.jsonl` or `.parquet` datasets.

73. **Resumable Hugging Face Model Fetcher with Quantization Picker**
    - **Idrak Capability:** `Idrak.Data.HuggingFaceModels` + `Downloader` + `ConsoleStatus` bridged to `IOperationTracker`.
    - **How It Works in Maswadda:** Enhances `SettingsDrawer` -> AI & Idrak with repo search, file-size previews, quantization selection (`Q4_K_M` vs `Q8_0`), and pause/resume progress notifications.

74. **Compressed Archive Smart Peek Card**
    - **Idrak Capability:** `Idrak.Data` archive and compressed stream readers.
    - **How It Works in Maswadda:** Dropping a `.zip` or `.tar.gz` file onto Maswadda lists its contents and lets an LLM summarize included READMEs/configs inside `QuickPreviewDrawer` without cluttering disk with manual extractions.

---

## 8. Personal Fine-Tuning, Distillation & Reinforcement Alignment (`Idrak.Text` Training, `Idrak.Reinforcement`)

75. **One-Click Personal LoRA / QLoRA Fine-Tuning from a Board**
    - **Idrak Capability:** `Idrak.Text.FineTuningSession` (LoRA, QLoRA-style frozen `int4`/`int8` base, DoRA over `ChatTranscript`, automatic OOM activation step-down).
    - **How It Works in Maswadda:** Select a curated board of domain notes/examples and train a lightweight personal LoRA adapter locally on your GPU—automatically fitting micro-batches to available VRAM.

76. **Teacher-to-Student Knowledge Distillation Workbench**
    - **Idrak Capability:** `Idrak.Text.Distillation` + `TeacherLogits` + `OnPolicyDistiller`.
    - **How It Works in Maswadda:** Uses a slow, accurate 14B/32B teacher model offline to distill board-specific reasoning patterns into a tiny 0.5B–1.5B student model for instant everyday Maswadda autocomplete.

77. **Implicit Keep/Delete Preference Tuning (DPO)**
    - **Idrak Capability:** `Idrak.Text.Reinforcement.PreferencePairs` + `PreferenceLosses` + `Trajectory`.
    - **How It Works in Maswadda:** Tracks (opt-in) which AI-suggested cards or rewrites the user keeps vs. discards/edits on the canvas, turning those `PreferenceChoice` pairs into offline DPO fine-tuning runs.

78. **Side-by-Side Local Model Evaluation Arena**
    - **Idrak Capability:** `Idrak.Text.Evaluation` + `AnswerScorer` (Exact Match, F1, CER, WER, Perplexity).
    - **How It Works in Maswadda:** Runs two local models (e.g., Qwen2.5 vs Gemma3, or Q4 vs Q8) against a set of linked test cards on a board and renders a crisp comparison scorecard card.

79. **Self-Play Study & Flashcard Question Generator**
    - **Idrak Capability:** `Idrak.Text.Reinforcement.PromptsEnvironment` + `TextRewards`.
    - **How It Works in Maswadda:** Generates scored Q&A study cards from dense textbook `Pdf` or lecture `Text` cards, filtering out vague or unanswerable prompts via `TextRewards` before placing them on the board.

80. **Verified C# Coding Task Sandbox Scorer**
    - **Idrak Capability:** `Idrak.Reinforcement.Plugins.Coding.CodingEnvironment`, `CSharpCodingPlugin`, `CodingTaskVerifier`, `ContainerSandbox`.
    - **How It Works in Maswadda:** When generating algorithmic or utility C# code cards, runs automated compile + unit-test verification in a sandbox and stamps verified code cards with a green "Verified" chip.

81. **Multi-Armed Bandit Default Style Optimizer**
    - **Idrak Capability:** `Idrak.Reinforcement.Plugins.Classic.BanditEnvironment` + `ScheduledPolicies`.
    - **How It Works in Maswadda:** Learns over time which summary format (bullets vs. paragraph vs. table) or bullet count the user accepts most frequently on specific board types and adapts defaults automatically.

82. **Live Training Run Monitor & Checkpoint Resumer**
    - **Idrak Capability:** `Idrak.Training.Trainer` (`ResumeFrom`), run tracking (`runs list|show|compare`), and telemetry events.
    - **How It Works in Maswadda:** Displays loss curves, tokens/sec, and pause/resume controls inside `NotificationCenterDrawer` / `AiWorkbenchDrawer` if a user runs a local LoRA or VITS voice fine-tuning job.

---

## 9. GPU Compute, Cross-Vendor Acceleration & Local Serving (`Idrak.Gpu`, `Idrak.AspNetCore`, `Idrak.Onnx.Runtime`, `Idrak.Cluster`, `Idrak.Network`)

83. **Zero-Dependency CUDA / Vulkan / HIP / SIMD CPU Backend Picker**
    - **Idrak Capability:** `Idrak.Gpu` (`CudaBackend` PTX/TensorCore, `VulkanBackend` SPIR-V/CooperativeMatrix, `HipBackend` GCN, SIMD CPU fallback).
    - **How It Works in Maswadda:** Detects NVIDIA, AMD, and Intel GPUs at startup with zero CUDA Toolkit/PyTorch install and lets users assign devices per workload (e.g., LLM on CUDA, Whisper on Vulkan or CPU) in `SettingsDrawer`.

84. **Idle Background GPU Kernel Pre-Tuning**
    - **Idrak Capability:** `Idrak.Gpu.Cuda.TuningCache`, `VulkanBackend.KernelTuning`, `HipKernelCache`.
    - **How It Works in Maswadda:** Runs Idrak's size-class kernel measurement during app idle time and persists the tuning cache so first-click OCR, transcription, or FIM triggers at peak speed immediately.

85. **VRAM Budget Guard & WPF Frame-Rate Protector**
    - **Idrak Capability:** `Idrak.Abstraction.Devices.ComputeResources` + `VulkanDriver.MemoryBudget` + `Idrak.Gpu.ReducedPrecision`.
    - **How It Works in Maswadda:** Caps Idrak's pooled GPU memory below a configurable threshold (e.g., 75% VRAM) so WPF's Direct3D UI rendering and smooth 60fps pan/zoom on `SpatialCanvasControl` never stutter.

86. **Embedded OpenAI-Compatible `/v1` Server Mode**
    - **Idrak Capability:** `Idrak.AspNetCore` (`IdrakEndpoints`, `ChatApi`, `CompletionsApi`, `ImageInputs`, API keys).
    - **How It Works in Maswadda:** Optional toggle in `SettingsDrawer` exposes Maswadda's loaded Idrak models at `http://127.0.0.1:<port>/v1` (chat completions, embeddings, vision) so browser clippers or local scripts can talk to the same engine.

87. **Smart Model Lease & Keep-Alive Memory Manager**
    - **Idrak Capability:** `Idrak.Inference.InferenceEngine` + `Idrak.Abstraction.Serving.KeepAlive` + `ModelHost`.
    - **How It Works in Maswadda:** Automatically keeps tiny FIM/embedding models pinned warm while unloading heavy VLM or Whisper weights after configurable idle minutes to free system RAM/VRAM.

88. **Drop-and-Run Custom `.onnx` Model Cards**
    - **Idrak Capability:** `Idrak.Onnx.Runtime.OnnxModule` + `Idrak.Onnx` (`OnnxImport`, `OnnxExport`).
    - **How It Works in Maswadda:** Dropping a custom `.onnx` model file onto the canvas registers it as a selectable predictor/embedder card that can classify or score connected `Image` or `Text` cards through Idrak's unified engine.

89. **Live GPU VRAM, Latency & Tokens/s Telemetry Pill**
    - **Idrak Capability:** `Idrak.Abstraction.Diagnostics` telemetry channel + `Idrak.Gpu` profiler.
    - **How It Works in Maswadda:** Renders a subtle, click-to-expand hardware pill in Maswadda's status bar showing active device (`CUDA` / `Vulkan` / `CPU`), allocated VRAM, and live generation speed (`tok/s`).

90. **Multi-GPU & LAN Workstation Split Inference**
    - **Idrak Capability:** `Idrak.Network` (`SharedMemoryTransport`, `TcpTransport`, `FastestSelector`, `NetworkProbe`) + `Idrak.Cluster` (`LocalhostCluster`, `InProcessCluster`).
    - **How It Works in Maswadda:** Power users with two GPUs—or a desktop GPU + laptop—can split large models or fan out batch OCR/transcription of 100 dropped files across devices seamlessly.

91. **Automatic Multimodal Batch Coalescing Queue**
    - **Idrak Capability:** `Idrak.Inference.InferenceEngine` batchers + `Idrak.Vision.RegionClassifier` batch spans.
    - **How It Works in Maswadda:** When a user drags 30 screenshots and 10 voice memos onto a board at once, Maswadda coalesces OCR, embedding, and transcription requests into batched GPU passes for massive throughput.

92. **Quantized KV-Cache (`int8` / `bfloat16`) Long-Board Mode**
    - **Idrak Capability:** `Idrak.Models` KV cache formats (`bfloat16`, `float32`, `int8`).
    - **How It Works in Maswadda:** Lets users enable `int8` KV caching in `SettingsDrawer` to fit 2x more selected board cards into context on 6 GB–8 GB GPUs.

---

## 10. Spatial Canvas UX, Workflows & End-to-End Orchestrations (Cross-Package Synergies)

93. **Selection-Aware Smart AI Contextual Bar**
    - **Idrak Capability:** Combined `Idrak.Vision` + `Idrak.Audio` + `Idrak.Text` + `Idrak.Mcp`.
    - **How It Works in Maswadda:** Dynamically adapts the floating selection bar on `SpatialCanvasControl` to the selected `CanvasItemType` mix (e.g., `Image` + `Audio` offers "Synthesize Brief"; multiple `Text` cards offer "Cluster & Link"; `Pdf` + `Link` offers "Compare Sources").

94. **"Board Morning Digest" Card & 60-Second Spoken Briefing**
    - **Idrak Capability:** `RetrievalIndex` + `ChatGenerator` + `VitsSynthesizer` (`UromanArabicRomanizer`).
    - **How It Works in Maswadda:** Summarizes all cards added or edited across boards in the last 24 hours into a pinned digest card plus an optional 60-second Arabic/English audio briefing card.

95. **Video Storyboard + Transcript + Chapter Card Unroller**
    - **Idrak Capability:** Maswadda's `VideoThumbnailExtractor` + `Idrak.Vision.Plugins` (VLM frame captioning) + `Idrak.Audio.Plugins.Whisper` + `Idrak.Audio.Subtitles`.
    - **How It Works in Maswadda:** Dropping a `Video` card onto the canvas offers "Unroll Video": extracts key visual frames, transcribes the audio track, aligns chapters, and builds a timeline strip of connected cards.

96. **One-Click `+ AI Branch` Mind-Map Sprout Handle**
    - **Idrak Capability:** `ChatJson` + `LenientJsonRepair` + Maswadda's `CanvasConnection` & `Board.IsGridSnapEnabled`.
    - **How It Works in Maswadda:** Hovering any `Text` card reveals a subtle `+ AI Branch` handle; clicking it generates 3–5 next-step questions, sub-tasks, or counterarguments as neatly spaced, grid-snapped child cards.

97. **"Ask This Viewport" Spatial Lens**
    - **Idrak Capability:** `Idrak.Text.Retrieval.Rag` scoped by `SpatialCanvasControl` world viewport (`ViewportState`).
    - **How It Works in Maswadda:** Zooming into a specific corner of a giant 1,000-card canvas and asking a question automatically scopes RAG retrieval solely to the `CanvasItem`s intersecting the current viewport bounds.

98. **Zero-Friction Drop-to-Enrich Background Pipeline**
    - **Idrak Capability:** `Idrak.Vision` + `Idrak.Audio` + `Idrak.Text.Retrieval` + `Idrak.Data` integrated with Maswadda's `ItemCaptureService` & `IOperationTracker`.
    - **How It Works in Maswadda:** An optional "Auto-Enrich Drops" toggle quietly extracts OCR text from dropped images, transcribes dropped voice memos, parses dropped `.csv`/`.parquet` schemas, and updates the vector index in the background without blocking drawing.

99. **Interactive Bilingual Study & Oral Quiz Mode in `QuickPreviewDrawer`**
    - **Idrak Capability:** `VitsSynthesizer` + `UromanArabicRomanizer` + `T5`/`Qwen` + `AnswerScorer`.
    - **How It Works in Maswadda:** Turns any study board into an interactive flashcard session inside `QuickPreviewDrawer` that reads questions aloud (Arabic or English), lets the user speak or type an answer, and scores recall accuracy.

100. **Portable Self-Contained `.ikm` + Board Vault Workspace Bundler**
     - **Idrak Capability:** `Idrak.Models.ModelPackage` (`.ikm`) + `Idrak.Text.Retrieval.RetrievalIndex` serialization + Maswadda `LocalVaultStorageService`.
     - **How It Works in Maswadda:** Exports an entire board—its SQLite items, media vault, serialized hybrid `RetrievalIndex`, and pinned tiny GGUF/LoRA `.ikm` package—into a single air-gapped, offline-ready folder or archive you can open on any Windows machine with zero setup.
