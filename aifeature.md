# Maswadda (`مَسْوَدَّة`) — Deduplicated Local AI Feature Catalog Powered by Idrak (Grouped by Level)

This catalog maps **distinct, non-overlapping AI capabilities** from the local **Idrak** (`D:\Projects\Idrak\test-output\worktrees\maswadda-main`) pure-.NET 10 deep-learning stack directly onto **Maswadda**'s spatial scratchpad primitives (`Board`, `BoardFolder`, `CanvasItem` across `Note`, `Code`, `BulletList`, `TreeView`, `TaskList`, `Link`, `EmbedBrowser`, `FolderShortcut`, `AppShortcut`, `BoardPortal`, `Image`, `Audio`, `Video`, `Pdf`, `CanvasConnection`, `QuickPreviewDrawer`, `QuickOpenOverlay`, and `AiWorkbenchDrawer`).

Every duplicate or overlapping concept has been merged so each entry delivers a **unique capability**, organized into **4 implementation levels**.

---

## Feature Tree Overview (Grouped by Level)

> Legend: `[✅]` Done & Verified · `[◐]` Partial / Foundation Port Implemented · `[ ]` Planned Roadmap

```text
Maswadda AI Features (Powered by Idrak)
│
├── Level 1: Foundation & Quick Wins (15/15 Complete ✅)
│   ├── [✅] L1.01  Inline Fill-in-the-Middle (FIM) Code & Text Autocomplete — Context-aware cursor completion using KV-cache reuse
│   ├── [✅] L1.02  Speculative-Decoding "Turbo Scratch" Drafting — Tiny draft model accelerating larger local generator streams
│   ├── [✅] L1.03  Bilingual Arabic <-> English Card Translator & Title Condenser — Seq2Seq translation with auto RTL/LTR flipping
│   ├── [✅] L1.04  Writing-System & Script Drift Guard — Prevents unexpected non-target script characters in bilingual replies
│   ├── [✅] L1.05  One-Click Format & Register Rewriter — Rewrites notes into Formal Arabic, tables, Markdown, or checklists via Jinja templates
│   ├── [✅] L1.06  Selection Token-Budget & Context Fit Pill — Real-time token counting across marquee-selected cards before LLM calls
│   ├── [✅] L1.07  Semantic Auto-Tagger, Accent & Task Classifier — Categorizes unstyled cards into Tasks, Ideas, Risks, or Decisions
│   ├── [✅] L1.08  Pure-.NET Vault Image Compactor & Thumbnail Optimizer — Lossy/lossless JPEG & PNG compression inside the local vault
│   ├── [✅] L1.09  Non-Destructive Whiteboard & Document Enhancement Sliders — Instant contrast, sharpen, and grayscale filters in preview
│   ├── [✅] L1.10  Zero-Dependency FLAC / MP3 / WAV Audio Transcoder — Built-in resampling & audio format conversion without FFmpeg
│   ├── [✅] L1.11  RNNoise Background Denoiser & Voice Cleanup — Strips fan, traffic, and clipping artifacts from recorded voice notes
│   ├── [✅] L1.12  Inline C# Code Card Syntax Verifier — Validates syntax and missing usings directly on Code elements
│   ├── [✅] L1.13  CUDA / Vulkan / HIP / CPU Compute Backend Picker — Selects GPU hardware per task without external runtime installs
│   ├── [✅] L1.14  Live GPU VRAM & Tokens/s Hardware Telemetry Pill — Real-time hardware utilization and throughput HUD
│   └── [✅] L1.15  Smart Model Lease & Idle Keep-Alive Manager — Keeps tiny FIM/embedder models warm while unloading heavy VLMs cleanly
│
├── Level 2: Interactive Spatial Canvas Workflows (Multi-Card, Media & UI Orchestrations)
│   ├── [ ] L2.01  Prompt-to-Spatial-Mind-Map Graph Generator — Materializes JSON topic breakdowns into positioned connected cards
│   ├── [ ] L2.02  Collapsible "Reasoning Trace" Minimal Child Cards — Captures Think-mode reasoning traces as linked foldable sub-cards
│   ├── [ ] L2.03  Branching Spatial Conversation Forks — Uses ancestor CanvasConnection chains as parallel ChatGenerator contexts
│   ├── [ ] L2.04  Interactive Line-by-Line Arabic/Latin OCR Overlay — Clickable CTC-recognized text lines over Images in QuickPreview
│   ├── [ ] L2.05  Perspective Sticky-Note & Receipt Deskew Rectifier — Flattens angled phone photos into crisp rectangular document cards
│   ├── [ ] L2.06  Foreground Sketch & Signature Isolator — Extracts clean ink strokes from shadowed paper captures onto the board
│   ├── [ ] L2.07  Screenshot-to-UI Region Splitter — Detects buttons, charts, and tables in images and crops them into child cards
│   ├── [ ] L2.08  Pixel-Accurate Subject Cutout Masker — Saves isolated foreground objects back into the local vault with clean alpha
│   ├── [ ] L2.09  Handwritten Grid & Symbol Batch Classifier — Classifies pasted flowchart shapes, checkboxes, and Arabic/Latin numerals
│   ├── [ ] L2.10  Image-Driven Board Palette Harmony Picker — Extracts dominant contrast-safe colors to style linked borders/backgrounds
│   ├── [ ] L2.11  Scan Shadow Cleanup & Contrast Normalizer — Removes desk glare and paper grain for Light/Dark readability
│   ├── [ ] L2.12  Exact Arabic/Bidi High-DPI Board Rasterizer — Headless UAX #9 shaped rendering for publication-grade board exports
│   ├── [ ] L2.13  Skeuomorphic Paper & Study Sheet Exporter — Renders notes onto ruled, grid, or archive paper styles for print
│   ├── [ ] L2.14  Live Microphone Streaming Dictation -> Auto-Spawned Cards — Streams speech to Text cards with silence-split branching
│   ├── [ ] L2.15  Silence-Based Long Recording Splitter — Slices long lecture/interview audio files into linked mini voice cards
│   ├── [ ] L2.16  Timestamped Bilingual Whisper Scrubber — Click-to-seek audio transcripts synced with AudioSpectrumBuilder waveforms
│   ├── [ ] L2.17  Automatic .srt / .vtt Subtitle Generator — Exports downloadable caption tracks synced inside the popup video previewer
│   ├── [ ] L2.18  Arabic & English Neural Text-to-Speech (VITS) Cards — Converts any Text or Summary card into a playable voice note
│   ├── [ ] L2.19  Word-Level Forced Audio-to-Script Highlighter — Highlights script words live during voice narration playback
│   ├── [ ] L2.20  Quantized KV-Cache Long-Board Context Mode — Enables int8/bfloat16 KV compression to double context capacity on 6-8 GB GPUs
│   └── [ ] L2.21  Batch Drop-to-Enrich Multimodal Background Queue — Coalesces bulk dropped images, PDFs, audio, and data files on GPU
│
├── Level 3: Deep Multimodal, Hybrid RAG & MCP Systems (Knowledge Graphs & Agents)
│   ├── [ ] L3.01  High-Res Whiteboard Pan-and-Scan Topology Exploder — Turns photographed whiteboards into editable connected card diagrams
│   ├── [ ] L3.02  Visual Multi-Page PDF Spatial Unroller — Converts multi-page PDFs into structured Markdown/table strips without Python
│   ├── [ ] L3.03  Math Formula & Table Photo-to-LaTeX / Markdown Extractor — Converts textbook equations and printed tables into Code/Markdown cards
│   ├── [ ] L3.04  UI Mockup Screenshot-to-XAML / HTML / React Generator — Translates pasted UI wireframes directly into working Code cards
│   ├── [ ] L3.05  Visual Similarity Moodboard Auto-Clusterer — Groups visually related screenshots by VisionTransformer embeddings
│   ├── [ ] L3.06  Meeting Recording-to-Action & TaskList Map Generator — Extracts Decisions, Tasks (TaskList cards), and Questions from audio
│   ├── [ ] L3.07  Direct Acoustic Audio-in-Chat Reasoning — Queries spoken tone and emphasis directly via cached log-mel features
│   ├── [◐] L3.08  Hybrid BM25 + Vector + RRF Cross-Board Search — Fuses keyword precision and semantic embeddings in Spotlight/Search
│   ├── [ ] L3.09  Cross-Encoder Precision Reranked Board Q&A — Reranks top vector/BM25 candidates before answer synthesis
│   ├── [ ] L3.10  Citation-Backed Answers with Click-to-Pan & Viewport Lens — Scopes RAG to visible cards with clickable navigation badges
│   ├── [ ] L3.11  Structure-Aware Long Document & Web Chunking — Indexes PDFs, files, and EmbedBrowser content with exact item provenance
│   ├── [ ] L3.12  Spatial Gravity Auto-Organizer & Tree Generator — Clusters cards by semantic proximity or generates foldable TreeView outlines
│   ├── [ ] L3.13  Semantic Mind-Map Link Suggester & Knowledge Gap Auditor — Proposes missing CanvasConnections and flags contradicting notes
│   ├── [ ] L3.14  Cross-Board Live "Related Memory" Peek — Surfaces semantically matching cards from other boards inside QuickPreview
│   ├── [ ] L3.15  Fuzzy Near-Duplicate Detector & Edge-Preserving Merge — Finds overlapping cards and merges them while preserving links
│   ├── [ ] L3.16  Incremental Background Delta Indexer — Re-embeds only edited/created SQLite items asynchronously
│   ├── [ ] L3.17  Maswadda as Local MCP Server & Shared Inference Pool — Exposes board tools and loaded models over /mcp for IDEs & scripts
│   ├── [◐] L3.18  External MCP Client Hub & Live Diagnostics Probe — Connects web search, GitHub, and filesystem MCP tools with health telemetry
│   ├── [◐] L3.19  MCP Web Research -> Synthesized Link & Browser Cluster — Turns web queries into summary cards linked to WebLink/Browser items
│   ├── [ ] L3.20  Universal Local Model Tool-Call Parser Auto-Router — Matches DeepSeek, Qwen3Coder, Harmony, or Mistral tool schemas automatically
│   ├── [ ] L3.21  Local Code Repo & Folder-to-TreeView Architecture Importer — Walks dropped folders/repos into navigable Code & TreeView maps
│   ├── [ ] L3.22  Drop-and-Inspect .parquet / .jsonl / .csv Data Explorer — Previews tables, schemas, and LLM queries on structured datasets
│   ├── [◐] L3.23  Hugging Face / GitHub / Kaggle / Archive Snippet Importer — Pulls remote datasets, model cards, and zip READMEs onto canvas
│   ├── [ ] L3.24  Interactive BPE / SentencePiece Token Boundary Visualizer — Highlights subword token splits for Arabic & English text
│   ├── [ ] L3.25  Video Storyboard + Chapter + Transcript Timeline Unroller — Combines VideoThumbnailExtractor, VLM frames, and Whisper segments
│   └── [ ] L3.26  Per-Board Hot-Swappable LoRA / DoRA Persona Adapters — Swaps lightweight task adapters in VRAM cleanly when switching pads
│
└── Level 4: Frontier Training, Distillation & Distributed Engines (Fine-Tuning, RL & Clusters)
    ├── [ ] L4.01  Canvas-to-Codebase Autonomous CodingAgent — Executes multi-file edits against pinned FolderShortcut codebases with approval
    ├── [ ] L4.02  Sandboxed Build & Test Verification Code Badge — Runs allowlisted dotnet/pytest/npm tests and stamps Code cards Verified
    ├── [ ] L4.03  Canvas-Native CodingAgent Tools & Replayable Transcripts — Lets coding agents log visual diagrams and step timelines onto pads
    ├── [ ] L4.04  Visual DatasetRecipe Pipeline Builder on Canvas — Connects dataset cards to Dedupe/Filter/Split/Mix nodes executed locally
    ├── [ ] L4.05  GGUF / Safetensors / .ikm / ONNX Model Inspector & Drop Runner — Inspects tensor shapes/VRAM or runs custom .onnx predictors inline
    ├── [ ] L4.06  Personal On-Device LoRA / QLoRA Board Fine-Tuning Studio — Trains custom adapters directly from curated Q&A board notes
    ├── [ ] L4.07  Teacher-to-Student Knowledge Distillation Workbench — Distills large 14B/32B board knowledge into fast 0.5B-1.5B FIM students
    ├── [ ] L4.08  Implicit Keep/Discard DPO Preference Alignment — Learns personal writing/diagram preferences from accepted vs. deleted cards
    ├── [ ] L4.09  Multi-Armed Bandit Adaptive Default Format Selector — Automatically tunes bullet styles, summary depth, and structure per board type
    ├── [ ] L4.10  Side-by-Side Local Model Arena & AnswerScorer — Benchmarks two local models/quantizations on board cards (F1, EM, WER, CER)
    ├── [ ] L4.11  Verified Coding Sandbox Reinforcement Evaluator — Compiles & executes generated Code cards against test suites automatically
    ├── [ ] L4.12  Board-to-Fine-Tuning Dataset & Synthetic OCR Exporter — Exports linked ground-truth pairs to ShareGPT .jsonl/.parquet or synthetic pages
    ├── [ ] L4.13  Oral Bilingual Study & Flashcard Quiz Mode — Voice-driven active recall scoring inside QuickPreviewDrawer
    ├── [ ] L4.14  OpenVoice Tone Cloning & VITS Custom Speaker Fine-Tuning — Clones user tone or trains a personal Arabic/English voice from audio cards
    ├── [ ] L4.15  Live Training Run Telemetry Monitor & Checkpoint Resumer — Tracks loss/gradients/VRAM with pause & ResumeFrom controls
    ├── [ ] L4.16  In-App LoRA Merger, Int4 Quantizer & .ikm Vault Bundler — Packages self-contained offline workspaces + models into portable archives
    ├── [ ] L4.17  Idle Background GPU Kernel Cache Pre-Tuning — Benchmarks CUDA/Vulkan/HIP kernels during idle time for peak startup speed
    ├── [ ] L4.18  WPF Direct3D VRAM Budget Capper & Frame-Rate Guard — Reserves GPU headroom so 60fps pan/zoom never stutters under AI load
    ├── [ ] L4.19  Embedded OpenAI-Compatible /v1 Local HTTP Gateway — Exposes Maswadda's loaded engine to browser clippers & local apps
    └── [ ] L4.20  Multi-GPU & LAN Workstation Cluster Split Inference — Distributes large weights or batch OCR/STT across local machines via Idrak.Cluster
```

---

## Level 1: Foundation & Quick Wins (15 Features)

*Lightweight, low-VRAM capabilities operating on individual cards or hardware configuration with immediate utility.*

1. **[L1.01] Inline Fill-in-the-Middle (FIM) Code & Text Autocomplete**
   - **Idrak Capability:** `Idrak.Abstraction.Generation.FillInMiddleFormats`, `FillInMiddleContext`, `FillInMiddleSnippet`, and `TextGenerator.KeepCache`.
   - **How It Works in Maswadda:** Inside any `Code` or `Text` card, passes text before/after the cursor plus connected `CanvasConnection` neighbor cards as `FillInMiddleSnippet` context while reusing KV caches across keystrokes for instant ghost completions.

2. **[L1.02] Speculative-Decoding "Turbo Scratch" Drafting**
   - **Idrak Capability:** `Idrak.Generation.TextGenerator.Speculative` (`StartDraft`, `GenerationOptions.Draft`).
   - **How It Works in Maswadda:** Uses a tiny 0.5B draft model paired with a larger 7B/14B verifier so multi-line boilerplate streams 2–3x faster onto cards without blocking the UI thread.

3. **[L1.03] Bilingual Arabic <-> English Card Translator & Title Condenser**
   - **Idrak Capability:** `Idrak.Text.Plugins.T5` (`T5Plugin`) + `Idrak.Generation.Seq2SeqGenerator` (`BeamSearch`).
   - **How It Works in Maswadda:** Translates any selected card between Arabic and English while updating `FlowDirection` RTL/LTR cleanly, or condenses long pasted paragraphs into crisp 4–6 word `CanvasItem.Title`s.

4. **[L1.04] Writing-System & Script Drift Guard**
   - **Idrak Capability:** `Idrak.Text.Generation.ReplyScripts` + `Idrak.Models.Tokenizers.UnicodeScripts`.
   - **How It Works in Maswadda:** Detects and prevents local models from drifting into unwanted scripts (e.g., stray English or CJK characters inside Arabic boards) by validating token outputs automatically.

5. **[L1.05] One-Click Format & Register Rewriter**
   - **Idrak Capability:** `Idrak.Text.ChatTemplates` + `Idrak.Text.Generation.ChatGenerator`.
   - **How It Works in Maswadda:** Contextual bar action transforms prose into Formal Arabic, BulletLists, Markdown tables, or TaskLists while preserving card position and styling.

6. **[L1.06] Selection Token-Budget & Context Fit Pill**
   - **Idrak Capability:** `Idrak.Models.PretrainedModelAdvisor` + `BpeTokenizer` / `PretrainedTokenizers`.
   - **How It Works in Maswadda:** Counts exact tokens across marquee-selected cards for the active model and warns before prompt overflow, offering one-click compaction.

7. **[L1.07] Semantic Auto-Tagger, Accent & Task Classifier**
   - **Idrak Capability:** `Idrak.Text.Generation.ChatJson` + `Idrak.Text.Plugins.Qwen` / `Gemma` / `Llama`.
   - **How It Works in Maswadda:** Automatically classifies notes into Categories (`Task`, `Decision`, `Risk`, `Idea`, `Reference`), setting Maswadda's `IsTask` flag, `BorderColor`, `AccentColor`, and `BackgroundColor` consistently.

8. **[L1.08] Pure-.NET Vault Image Compactor & Thumbnail Optimizer**
   - **Idrak Capability:** `Idrak.Imaging.JpegCodec`, `JpegEncoder`, and `PillowImageOps`.
   - **How It Works in Maswadda:** Shrinks oversized PNG/BMP clipboard captures in `LocalVaultStorageService` with zero native binaries to keep local vault storage fast and compact.

9. **[L1.09] Non-Destructive Whiteboard & Document Enhancement Sliders**
   - **Idrak Capability:** `Idrak.Imaging.PillowImageOps.Filters` (autocontrast, sharpen, brightness, contrast, grayscale, blur).
   - **How It Works in Maswadda:** Adds quick image enhancement presets inside `QuickPreviewDrawer` ("Boost Whiteboard Ink", "Crisp Receipt") prior to OCR or sharing.

10. **[L1.10] Zero-Dependency FLAC / MP3 / WAV Audio Transcoder**
    - **Idrak Capability:** `Idrak.Audio.FlacCodec`, `Mp3Codec`, `Mp3Encoder`, `WavCodec`, `WavEncoder`, `Resampler`.
    - **How It Works in Maswadda:** Normalizes dropped audio files into uniform 16kHz PCM for Whisper or exports compact `.mp3` clips straight out of the vault with no FFmpeg dependency.

11. **[L1.11] RNNoise Background Denoiser & Voice Cleanup**
    - **Idrak Capability:** `Idrak.Audio.Plugins.RnNoise.RnNoiseDenoiser` + `Idrak.Audio.AudioCleaning` (`CleaningProcessors`).
    - **How It Works in Maswadda:** One-click "Clean Audio" removes background room hum, wind, and clipping from recorded voice memos inside `Audio` cards.

12. **[L1.12] Inline C# Code Card Syntax Verifier**
    - **Idrak Capability:** `Idrak.Text.Plugins.CSharp.CSharpSyntax` + `CSharpTaskFamilies`.
    - **How It Works in Maswadda:** Validates syntax and missing `using` directives directly inside `CanvasItemType.Code` cards before copying code into an IDE.

13. **[L1.13] CUDA / Vulkan / HIP / CPU Compute Backend Picker**
    - **Idrak Capability:** `Idrak.Gpu` (`CudaBackend`, `VulkanBackend`, `HipBackend`, SIMD CPU).
    - **How It Works in Maswadda:** Assigns NVIDIA CUDA, AMD/Intel Vulkan/HIP, or CPU independently per feature (e.g., VLM on CUDA, Whisper on CPU) inside `SettingsDrawer`.

14. **[L1.14] Live GPU VRAM & Tokens/s Hardware Telemetry Pill**
    - **Idrak Capability:** `Idrak.Abstraction.Diagnostics` telemetry channel + `Idrak.Gpu` profiler.
    - **How It Works in Maswadda:** Shows active backend, allocated GPU VRAM, and live token throughput (`tok/s`) right in the app status strip.

15. **[L1.15] Smart Model Lease & Idle Keep-Alive Manager**
    - **Idrak Capability:** `Idrak.Inference.InferenceEngine` + `Idrak.Abstraction.Serving.KeepAlive` + `ModelHost`.
    - **How It Works in Maswadda:** Pins tiny FIM/embedding models warm while automatically unloading heavy VLMs/Whisper weights after configurable idle minutes.

---

## Level 2: Interactive Spatial Canvas Workflows (21 Features)

*Multi-card canvas layouts, vision geometry transforms, live voice/subtitle workflows, and hardware/batch UX.*

16. **[L2.01] Prompt-to-Spatial-Mind-Map Graph Generator**
    - **Idrak Capability:** `Idrak.Text.Generation.ChatJson` + `Idrak.Text.LenientJsonRepair`.
    - **How It Works in Maswadda:** Generates a repaired JSON graph from a single prompt and materializes positioned cards wired with labeled `CanvasConnection` edges.

17. **[L2.02] Collapsible "Reasoning Trace" Minimal Child Cards**
    - **Idrak Capability:** `Idrak.Abstraction.Generation.ChatRequest.Think` (`Qwen3`, `DeepSeek`, `Harmony`).
    - **How It Works in Maswadda:** Separates chain-of-thought reasoning traces into foldable/collapsed (`IsCollapsed = true`) muted child cards linked with dashed "Reasoning" edges.

18. **[L2.03] Branching Spatial Conversation Forks**
    - **Idrak Capability:** `Idrak.Text.Generation.Conversation` + `ChatGenerator` prefix cache reuse.
    - **How It Works in Maswadda:** Draw `CanvasConnection` arrows from any card to multiple branch prompts to explore parallel threads, passing each card's ancestor path cleanly.

19. **[L2.04] Interactive Line-by-Line Arabic/Latin OCR Overlay**
    - **Idrak Capability:** `Idrak.Vision.ProjectionLineSegmenter` + `ModelLineReader` + `CrnnRecognizer`.
    - **How It Works in Maswadda:** Overlays clickable CTC line boxes inside `QuickPreviewDrawer` over `Image` cards so clicking a single Arabic or English line spawns a `Text` card.

20. **[L2.05] Perspective Sticky-Note & Receipt Deskew Rectifier**
    - **Idrak Capability:** `Idrak.Vision.ImageWarp` + `Idrak.Imaging.ImageTransforms`.
    - **How It Works in Maswadda:** Automatically flattens skewed phone photos of whiteboards, sticky notes, or receipts into crisp rectangular cards before OCR.

21. **[L2.06] Foreground Sketch & Signature Isolator**
    - **Idrak Capability:** `Idrak.Vision.Foreground` + `ConnectedComponents` + `ContentFrame`.
    - **How It Works in Maswadda:** Extracts ink strokes or handwritten sketches from shadowed paper captures, replacing cluttered backgrounds with clean transparent PNG cutouts.

22. **[L2.07] Screenshot-to-UI Region Splitter**
    - **Idrak Capability:** `Idrak.Vision.ModelDetector` + `NonMaxSuppression` + `BoxMatching`.
    - **How It Works in Maswadda:** Detects charts, logos, panels, or tables inside a dense screenshot card and crops each bounding box into its own child `Image` card.

23. **[L2.08] Pixel-Accurate Subject Cutout Masker**
    - **Idrak Capability:** `Idrak.Vision.ModelSegmenter` + `SegmentationMetrics`.
    - **How It Works in Maswadda:** Isolates foreground objects from cluttered screenshots via pixel segmentation masks and saves crisp transparent PNG cards back into the vault.

24. **[L2.09] Handwritten Grid & Symbol Batch Classifier**
    - **Idrak Capability:** `Idrak.Vision.RegionClassifier` + `ContentFrame.Extract` (zero-allocation span batching).
    - **How It Works in Maswadda:** Rapidly classifies grids of handwritten numerals, checkboxes, or Arabic digits into structured `TaskList` or `Text` cards.

25. **[L2.10] Image-Driven Board Palette Harmony Picker**
    - **Idrak Capability:** `Idrak.Vision.ChannelStatistics`.
    - **How It Works in Maswadda:** Samples contrast-safe color palettes from an anchor moodboard image and applies matching `BorderColor`, `AccentColor`, and `BackgroundColor` styling to linked cards.

26. **[L2.11] Scan Shadow Cleanup & Contrast Normalizer**
    - **Idrak Capability:** `Idrak.Imaging.ScanTransforms` + `PaperTransforms` + `ImagePreprocessor`.
    - **How It Works in Maswadda:** Strips uneven desk lighting, folds, and shadows on document photos so scanned text reads cleanly in Light, Dark, and Dracula themes.

27. **[L2.12] Exact Arabic/Bidi High-DPI Board Rasterizer**
    - **Idrak Capability:** `Idrak.Imaging.TextLayout`, `ArabicShaper`, `ArabicPresentationForms`, `Bidi` (UAX #9), `OpenTypeShaper`.
    - **How It Works in Maswadda:** Renders full boards with complex Arabic ligatures and mixed RTL/LTR runs cleanly in pure C# for crisp headless exports.

28. **[L2.13] Skeuomorphic Paper & Study Sheet Exporter**
    - **Idrak Capability:** `Idrak.Imaging.PaperEffects` (lined, grid, sticky, dogear, sunfade, guilloche) + `ShapesLayout` + `CoverageRasterizer`.
    - **How It Works in Maswadda:** Exports selected notes and diagram edges onto printable lined notebooks or clean publication PNG sheets.

29. **[L2.14] Live Microphone Streaming Dictation -> Auto-Spawned Cards**
    - **Idrak Capability:** `Idrak.Audio.LiveTranscriber` (`StepSeconds`, `SilenceSeconds`, `KeepUp`) + `WinmmCapture` + `WhisperRecognizer`.
    - **How It Works in Maswadda:** Streams real-time speech into a live `Text` card; pausing past `SilenceSeconds` commits the note and automatically opens a connected follow-up thought card.

30. **[L2.15] Silence-Based Long Recording Splitter**
    - **Idrak Capability:** `Idrak.Audio.AudioSplitting` (`silence` and `seconds` splitters).
    - **How It Works in Maswadda:** Splits 60-minute meetings or lectures into sequential, bite-sized `Audio` cards at natural pauses across the canvas.

31. **[L2.16] Timestamped Bilingual Whisper Scrubber**
    - **Idrak Capability:** `Idrak.Audio.Plugins.Whisper.WhisperRecognizer` (timestamped segment tokens).
    - **How It Works in Maswadda:** Pairs Maswadda's `AudioSpectrumBuilder` waveform with timestamped transcript lines; clicking any sentence jumps audio playback directly to that timestamp.

32. **[L2.17] Automatic `.srt` / `.vtt` Subtitle Generator**
    - **Idrak Capability:** `Idrak.Audio.Subtitles` (`Subtitles.Srt`, `Subtitles.Vtt`).
    - **How It Works in Maswadda:** Extracts timed captions from any `Video` or `Audio` card as downloadable `.srt`/`.vtt` files and overlays synced subtitles in `QuickPreviewDrawer`.

33. **[L2.18] Arabic & English Neural Text-to-Speech (VITS) Cards**
    - **Idrak Capability:** `Idrak.Audio.Plugins.Vits.VitsSynthesizer` + `UromanArabicRomanizer` + `EspeakNgPhonemizer` + `WinmmPlayback`.
    - **How It Works in Maswadda:** Synthesizes any selected card (Arabic or English) into a playable `Audio` voice card with real waveform visualization for hands-free listening.

34. **[L2.19] Word-Level Forced Audio-to-Script Highlighter**
    - **Idrak Capability:** `Idrak.Audio.SpeechAlignments` + `CtcAlignment`.
    - **How It Works in Maswadda:** Aligns a `Text` card script with a linked `Audio` narration card so each word highlights dynamically in sync with playback.

35. **[L2.20] Quantized KV-Cache Long-Board Context Mode**
    - **Idrak Capability:** `Idrak.Models` KV-cache precision (`int8`, `bfloat16`).
    - **How It Works in Maswadda:** Compresses KV caches in `SettingsDrawer` to fit twice as many selected cards into context on 6–8 GB GPUs.

36. **[L2.21] Batch Drop-to-Enrich Multimodal Background Queue**
    - **Idrak Capability:** `Idrak.Inference.InferenceEngine` batching + `Idrak.Vision` + `Idrak.Audio` + `Idrak.Data` + `IOperationTracker`.
    - **How It Works in Maswadda:** When 30+ images, PDFs, audio clips, and data files are dropped together, batches OCR/transcription/indexing in background GPU passes while reporting unified progress.

---

## Level 3: Deep Multimodal, Hybrid RAG & MCP Systems (26 Features)

*Full VLM vision understanding, hybrid vector/BM25 retrieval graphs, MCP tool hubs, and codebase/dataset intelligence.*

37. **[L3.01] High-Res Whiteboard Pan-and-Scan Topology Exploder**
    - **Idrak Capability:** `Idrak.Vision.Plugins.Gemma.Gemma3Vision` + `Gemma3PanAndScan` + `ImageReader`.
    - **How It Works in Maswadda:** Reads dense physical whiteboard photos across high-res tiles and materializes every box/sticky and arrow into editable Maswadda cards and `CanvasConnection`s.

38. **[L3.02] Visual Multi-Page PDF Spatial Unroller**
    - **Idrak Capability:** `Idrak.Vision.Plugins.Qwen.QwenVision` (`Qwen2.5-VL` / `Qwen2-VL`) + `Llava`.
    - **How It Works in Maswadda:** Right-clicking a `Pdf` card unrolls each page into structured `Markdown`, `Code`, or `BulletList` cards horizontally across the scratchpad with zero Python dependencies.

39. **[L3.03] Math Formula & Table Photo-to-LaTeX / Markdown Extractor**
    - **Idrak Capability:** `Idrak.Vision.Plugins.Gemma.Gemma3Vision` / `QwenVision` + `ContentFrame`.
    - **How It Works in Maswadda:** Turns photographed equations or financial tables into editable LaTeX formulas and clean Markdown tables linked back to the photo.

40. **[L3.04] UI Mockup Screenshot-to-XAML / HTML / React Generator**
    - **Idrak Capability:** `Idrak.Vision.Plugins.Qwen.QwenVision` + `Qwen3CoderToolCallParser`.
    - **How It Works in Maswadda:** Generates working WPF XAML, Tailwind HTML, or React `Code` cards (complete with language tag and line numbers) straight from a dropped UI screenshot.

41. **[L3.05] Visual Similarity Moodboard Auto-Clusterer**
    - **Idrak Capability:** `Idrak.Vision.Layers.VisionTransformer` / `Idrak.Vision.Plugins.IdrakVision` embeddings.
    - **How It Works in Maswadda:** Clusters dozens of dropped design screenshots or photos on a board into clean visual neighborhoods grouped under `SectionHeader` banners.

42. **[L3.06] Meeting Recording-to-Action & TaskList Map Generator**
    - **Idrak Capability:** `WhisperRecognizer` + `AudioSplitting` + `ChatJson`.
    - **How It Works in Maswadda:** Transcribes meeting audio into linked topic cards: Decisions (`Markdown`), Owners/Next Steps (native `TaskList` cards wired into the Dashboard), and Open Questions.

43. **[L3.07] Direct Acoustic Audio-in-Chat Reasoning**
    - **Idrak Capability:** `Idrak.Audio.ChatAudioParts` (`ISoftPartSource`, cached `IFeatureCache` log-mel) + `IdrakAudio`.
    - **How It Works in Maswadda:** Queries spoken emphasis, hesitation, or background cues directly from an `Audio` card inside `AiWorkbenchDrawer` without losing acoustic detail to text-only transcripts.

44. **[L3.08] Hybrid BM25 + Vector + RRF Cross-Board Search**
    - **Idrak Capability:** `Idrak.Text.Retrieval.RetrievalIndex` (`KeywordIndexes` BM25 + `TextEncoder` + `VectorIndex` + Reciprocal Rank Fusion).
    - **How It Works in Maswadda:** Enhances Spotlight Quick Open (`Ctrl+P`) and Top Search so exact identifiers and semantic Arabic/English meanings fuse cleanly across all `Board`s and `BoardFolder`s.

45. **[L3.09] Cross-Encoder Precision Reranked Board Q&A**
    - **Idrak Capability:** `Idrak.Text.Retrieval.CrossEncoder` + `RagBuilder.Rerank`.
    - **How It Works in Maswadda:** Filters top-25 rough vector hits down to the sharpest 5 passages on large 500+ card scratchpads before prompting the generator.

46. **[L3.10] Citation-Backed Answers with Click-to-Pan & Viewport Lens**
    - **Idrak Capability:** `Idrak.Text.Retrieval.Rag` (`RagPipeline.AskAsync`, `Citation` `[1]`, `[2]`).
    - **How It Works in Maswadda:** Supports "Ask Current Viewport" (filtering to items inside the camera's visible world rectangle) and places clickable `[1]` badges on answers that pan `SpatialCanvasControl` directly to cited cards.

47. **[L3.11] Structure-Aware Long Document & Web Chunking**
    - **Idrak Capability:** `Idrak.Text.Retrieval.Chunking`.
    - **How It Works in Maswadda:** Splits massive `Pdf`, `Markdown`, and scraped `Link`/`EmbedBrowser` pages into overlapping chunks tagged with parent `CanvasItem.Id` and page offsets.

48. **[L3.12] Spatial Gravity Auto-Organizer & Tree Generator**
    - **Idrak Capability:** `Idrak.Text.Retrieval.TextEncoder` / `IEmbedder` + cosine clustering + `ChatJson`.
    - **How It Works in Maswadda:** Re-arranges scattered cards into non-overlapping topic clusters or synthesizes a board-wide foldable `CanvasItemType.TreeView` table of contents linking to every group.

49. **[L3.13] Semantic Mind-Map Link Suggester & Knowledge Gap Auditor**
    - **Idrak Capability:** `VectorIndex` + `CrossEncoder` + `ChatGenerator`.
    - **How It Works in Maswadda:** Proposes dotted ghost `CanvasConnection` edges ("Supports", "Contradicts", "Depends on"), flags conflicting claims across notes, and drops an Audit Report card.

50. **[L3.14] Cross-Board Live "Related Memory" Peek**
    - **Idrak Capability:** `Idrak.Abstraction.Retrieval.InMemoryVectorStore` persisted vault index.
    - **How It Works in Maswadda:** Shows top-3 semantically related cards from other scratchpads inside `QuickPreviewDrawer` while editing, with one-click `BoardPortal` creation.

51. **[L3.15] Fuzzy Near-Duplicate Detector & Edge-Preserving Merge**
    - **Idrak Capability:** `Idrak.Text.SemiGlobalMatcher` + `VectorIndex` + `ChatGenerator`.
    - **How It Works in Maswadda:** Spots overlapping/copy-pasted notes across crowded boards, merges them cleanly into one synthesized card, and rewires all incoming/outgoing `CanvasConnection`s automatically.

52. **[L3.16] Incremental Background Delta Indexer**
    - **Idrak Capability:** `IEmbedder` + `RetrievalIndex`.
    - **How It Works in Maswadda:** Embeds only newly inserted/updated `CanvasItem` rows whenever SQLite saves, keeping cross-board semantic search instantaneous.

53. **[L3.17] Maswadda as Local MCP Server & Shared Inference Pool**
    - **Idrak Capability:** `Idrak.Mcp.McpHost` (`HttpServerTransportKind` / `StdioServerTransportKind`) + `McpTools.ModelTools` + `ServerTools`.
    - **How It Works in Maswadda:** Exposes `/mcp` with bearer auth offering both board actions (`list_boards`, `read_canvas_items`, `drop_card`) and Maswadda's already-loaded Idrak models (`generate`, `chat`, `embed`) to VS Code, Cursor, or local scripts without duplicating VRAM.

54. **[L3.18] External MCP Client Hub & Live Diagnostics Probe**
    - **Idrak Capability:** `Idrak.Mcp.Diagnostics.McpProbe` + `McpTelemetry` + `ToolRegistry`.
    - **How It Works in Maswadda:** Lets users configure GitHub, SQLite, filesystem, and search MCP servers in `SettingsDrawer` with live latency checks and tool schema validation.

55. **[L3.19] MCP Web Research -> Synthesized Link & Browser Cluster**
    - **Idrak Capability:** `Idrak.Mcp` web tools + `ChatJson`.
    - **How It Works in Maswadda:** Executes research queries and spawns a synthesized `Markdown` summary wired to clickable `Link` / `EmbedBrowser` cards you can browse directly in the popup viewer.

56. **[L3.20] Universal Local Model Tool-Call Parser Auto-Router**
    - **Idrak Capability:** `Idrak.Text.Plugins` parsers (`DeepSeek`, `Harmony`, `Mistral`, `Qwen3Coder`, `json`, `pythonic`).
    - **How It Works in Maswadda:** Auto-selects the right function-calling parser for whichever GGUF/Safetensors model is loaded so MCP tools never break across model families.

57. **[L3.21] Local Code Repo & Folder-to-TreeView Architecture Importer**
    - **Idrak Capability:** `Idrak.Data.Code.CodeExtractor` + `FileTextFamily`.
    - **How It Works in Maswadda:** Dragging a local project folder or pasting a `FolderShortcut` onto the board walks source files cleanly into a foldable `TreeView` overview plus key `Code` summary cards.

58. **[L3.22] Drop-and-Inspect `.parquet` / `.jsonl` / `.csv` Data Explorer**
    - **Idrak Capability:** `Idrak.Data.Parquet.ParquetFile`, `DataFiles`, `TableSamples`.
    - **How It Works in Maswadda:** Renders dataset row counts, schema columns, sample previews, and natural-language SQL/row filtering in `QuickPreviewDrawer`.

59. **[L3.23] Hugging Face / GitHub / Kaggle / Archive Snippet Importer**
    - **Idrak Capability:** `Idrak.Data.Sources` & `DatasetSources` (`hf`, `github`, `kaggle`, `zenodo`, `http`) + `Idrak.Data.HuggingFaceModels` + `Downloader` + compressed archive readers.
    - **How It Works in Maswadda:** Imports dataset samples, GitHub raw files, archive README previews (`.zip`/`.tar.gz`), and lets users browse/download quantized models in `SettingsDrawer` via `IOperationTracker`.

60. **[L3.24] Interactive BPE / SentencePiece Token Boundary Visualizer**
    - **Idrak Capability:** `Idrak.Models.BpeTokenizer`, `SentencePieceModel`, `WordPieceTokenizer`, `UnigramTokenizer`.
    - **How It Works in Maswadda:** Highlights color-coded subword token splits for Arabic & English text inside `QuickPreviewDrawer` to inspect prompt efficiency.

61. **[L3.25] Video Storyboard + Chapter + Transcript Timeline Unroller**
    - **Idrak Capability:** Maswadda `VideoThumbnailExtractor` + `Idrak.Vision.Plugins` (VLM captioning) + `WhisperRecognizer` + `Subtitles`.
    - **How It Works in Maswadda:** Unrolls dropped `Video` cards into visual keyframes paired with aligned audio transcript segments along a horizontal timeline.

62. **[L3.26] Per-Board Hot-Swappable LoRA / DoRA Persona Adapters**
    - **Idrak Capability:** `Idrak.Models.PeftAdapters` (LoRA, DoRA, rsLoRA runtime swap over shared base weights).
    - **How It Works in Maswadda:** Binds domain adapters ("C# Architect", "Arabic Legal", "Academic Editor") per `Board` so switching scratchpads hot-swaps tiny adapters without reloading multi-GB base weights.

---

## Level 4: Frontier Training, Distillation & Distributed Engines (20 Features)

*Autonomous coding agents, on-device training/distillation/RL, voice cloning studios, custom ONNX execution, and multi-device clusters.*

63. **[L4.01] Canvas-to-Codebase Autonomous `CodingAgent`**
    - **Idrak Capability:** `Idrak.Text.Generation.CodingAgent` + `CodingTools` + `CSharpLanguagePlugin` / `TypeScriptLanguagePlugin` / `PythonLanguagePlugin`.
    - **How It Works in Maswadda:** Wire spec notes, UI screenshots, and `Code` cards to a `FolderShortcut` repo card to run interactive multi-file codebase edits with step-by-step approval.

64. **[L4.02] Sandboxed Build & Test Verification Code Badge**
    - **Idrak Capability:** `Idrak.Text.Generation.ProcessCommandSandbox` + allowlisted `dotnet test` / `pytest` / `npm test` runners.
    - **How It Works in Maswadda:** Runs workspace test/build checks safely in a sandbox and pins live pass/fail counts directly onto code and architecture cards.

65. **[L4.03] Canvas-Native `CodingAgent` Tools & Replayable Transcripts**
    - **Idrak Capability:** `AgentOptions.ExtraTools` (`ITool`) + `Idrak.Text.ChatTranscript` + `CodingAgentRun`.
    - **How It Works in Maswadda:** Gives the agent tools (`create_card`, `connect_cards`, `update_code_card`) while recording replayable step-by-step diff and tool-call cards on the board.

66. **[L4.04] Visual `DatasetRecipe` Pipeline Builder on Canvas**
    - **Idrak Capability:** `Idrak.Data.DatasetRecipe` (filter, map, shuffle, deduplicate, split, mix).
    - **How It Works in Maswadda:** Connects dataset `File` cards visually to transformation cards with `CanvasConnection` arrows and executes data prep locally in pure C#.

67. **[L4.05] GGUF / Safetensors / `.ikm` / `.onnx` Inspector & Drop Predictor**
    - **Idrak Capability:** `Idrak.Models.GgufModel`, `SafeTensors`, `PyTorchCheckpoint`, `ModelPackageReaderExtensions`, `Idrak.Onnx.Runtime.OnnxModule` (`OnnxImport`/`OnnxExport`).
    - **How It Works in Maswadda:** Drop model files to inspect quantization/VRAM specs without pickle risks, or wire a custom `.onnx` classifier/embedder card directly to `Image`/`Text` cards on the canvas.

68. **[L4.06] Personal On-Device LoRA / QLoRA Board Fine-Tuning Studio**
    - **Idrak Capability:** `Idrak.Text.FineTuningSession` (frozen `int4`/`int8` base + LoRA/DoRA + auto OOM batch step-down).
    - **How It Works in Maswadda:** Fine-tunes a personal adapter locally directly from curated board notes and linked Q&A pairs while automatically respecting GPU memory limits.

69. **[L4.07] Teacher-to-Student Knowledge Distillation Workbench**
    - **Idrak Capability:** `Idrak.Text.Distillation` + `TeacherLogits` + `OnPolicyDistiller`.
    - **How It Works in Maswadda:** Uses a heavy 14B/32B teacher model offline to distill domain style and reasoning from your boards into a fast 0.5B–1.5B student for everyday autocomplete.

70. **[L4.08] Implicit Keep/Discard DPO Preference Alignment**
    - **Idrak Capability:** `Idrak.Text.Reinforcement.PreferencePairs` + `PreferenceLosses` + `Trajectory`.
    - **How It Works in Maswadda:** Opt-in preference tracker learns from kept vs. deleted/edited AI cards on the canvas and runs offline DPO tuning to match your writing taste.

71. **[L4.09] Multi-Armed Bandit Adaptive Default Format Selector**
    - **Idrak Capability:** `Idrak.Reinforcement.Plugins.Classic.BanditEnvironment` + `ScheduledPolicies`.
    - **How It Works in Maswadda:** Automatically adapts default card styles, bullet markers, and summary depth based on which AI outputs you keep per board category.

72. **[L4.10] Side-by-Side Local Model Arena & `AnswerScorer`**
    - **Idrak Capability:** `Idrak.Text.Evaluation` + `AnswerScorer` (Exact Match, F1, CER, WER, Perplexity).
    - **How It Works in Maswadda:** Evaluates two local models or quantizations (`Q4_K_M` vs `Q8_0`) against linked ground-truth cards and generates a scored comparison table card.

73. **[L4.11] Verified Coding Sandbox Reinforcement Evaluator**
    - **Idrak Capability:** `Idrak.Reinforcement.Plugins.Coding.CodingEnvironment`, `CSharpCodingPlugin`, `CodingTaskVerifier`, `ContainerSandbox`.
    - **How It Works in Maswadda:** Automatically compiles and runs unit assertions against candidate generated `Code` cards, stamping verified snippets green.

74. **[L4.12] Board-to-Fine-Tuning Dataset & Synthetic OCR Exporter**
    - **Idrak Capability:** `Idrak.Data.ChatRows`, `AnnotationFiles` (`.jsonl`/`.parquet`) + `Idrak.Text.SyntheticPages` + `Idrak.Imaging.PaperEffects`.
    - **How It Works in Maswadda:** Exports linked `Prompt -> Reply`, `Audio -> Transcript`, or `Text -> Synthetic Scanned Page` pairs for training custom LLMs or `CrnnRecognizer` OCR models.

75. **[L4.13] Oral Bilingual Study & Flashcard Quiz Mode**
    - **Idrak Capability:** `VitsSynthesizer` + `UromanArabicRomanizer` + `WhisperRecognizer` + `AnswerScorer`.
    - **How It Works in Maswadda:** Turns a study board into an interactive spoken/typed Q&A tutor inside `QuickPreviewDrawer` that reads questions aloud in Arabic or English and grades answers.

76. **[L4.14] OpenVoice Tone Cloning & VITS Custom Speaker Fine-Tuning**
    - **Idrak Capability:** `Idrak.Audio.Plugins.OpenVoice` (`FolderVoiceStore`) + `Idrak.Audio.AdversarialSynthesisTrainer` (`SpeechTrainer`, 215x real-time VITS fine-tuning).
    - **How It Works in Maswadda:** Registers a short user recording in `FolderVoiceStore` for instant tone-cloned note readback, or trains a custom personal voice model from curated board voice cards.

77. **[L4.15] Live Training Run Telemetry Monitor & Checkpoint Resumer**
    - **Idrak Capability:** `Idrak.Training.Trainer` (`ResumeFrom`) + CLI/telemetry run tracking (`runs list|show|compare`).
    - **How It Works in Maswadda:** Renders loss curves, throughput, and pause/resume controls inside `NotificationCenterDrawer` during local LoRA, distillation, or voice training jobs.

78. **[L4.16] In-App LoRA Merger, Int4 Quantizer & `.ikm` Vault Bundler**
    - **Idrak Capability:** `Idrak.Models.PeftAdapters` merge + `int4`/`int8` packing + `.ikm` `ModelPackage` + serialized `RetrievalIndex`.
    - **How It Works in Maswadda:** Bundles an entire scratchpad (SQLite board, media vault, vector index, and merged `.ikm` tiny model) into one offline, self-contained portable package.

79. **[L4.17] Idle Background GPU Kernel Cache Pre-Tuning**
    - **Idrak Capability:** `Idrak.Gpu.Cuda.TuningCache`, `VulkanBackend.KernelTuning`, `HipKernelCache`.
    - **How It Works in Maswadda:** Profiles kernel tile configurations during idle periods so first-click OCR, transcription, or LLM inference runs at peak hardware speed.

80. **[L4.18] WPF Direct3D VRAM Budget Capper & Frame-Rate Guard**
    - **Idrak Capability:** `Idrak.Abstraction.Devices.ComputeResources` + `VulkanDriver.MemoryBudget` + `Idrak.Gpu.ReducedPrecision`.
    - **How It Works in Maswadda:** Enforces a strict VRAM ceiling (e.g., 75%) so WPF's hardware-accelerated canvas pan/zoom stays locked at smooth frame rates during heavy AI inference.

81. **[L4.19] Embedded OpenAI-Compatible `/v1` Local HTTP Gateway**
    - **Idrak Capability:** `Idrak.AspNetCore` (`IdrakEndpoints`, `ChatApi`, `CompletionsApi`, `ImageInputs`, API keys).
    - **How It Works in Maswadda:** Exposes local Idrak models at `http://127.0.0.1:<port>/v1` so browser extensions, external clippers, and scripts share Maswadda's warm models cleanly.

82. **[L4.20] Multi-GPU & LAN Workstation Cluster Split Inference**
    - **Idrak Capability:** `Idrak.Network` (`SharedMemoryTransport`, `TcpTransport`, `FastestSelector`, `NetworkProbe`) + `Idrak.Cluster` (`LocalhostCluster`, `InProcessCluster`).
    - **How It Works in Maswadda:** Pools multiple local GPUs or workstation peers over LAN to shard oversized checkpoints or fan out massive multi-file OCR/audio transcription batches.
