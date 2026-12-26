# Idrak AI features: applications

This document lists every AI capability described in Idrak's `docs/applications.md`. For each one it says what it does, whether Maswadda can use it now, and what Maswadda would gain.

## 1. Source and legend

- **Source:** `docs/applications.md` on Idrak's branch `app-catalog`, commit `12cba201` (24 Dec 2026).
- **What Maswadda uses:** Idrak packages built from commit `c7fc4844` (Idrak's `migration`, 26 Dec 2026), since 26 December 2026.
- **Why this matters:** each feature below was checked in the code of the version Maswadda used before, `5d718ed6`. Rows that say "newer branch" were missing there. They should now be in the packages, but check each one in the code of `c7fc4844` before you use it, because names have changed.
- **How it was checked:** library types and command names were searched in the source code. Nothing was built or run, so quality and speed are not confirmed.
- **Coverage:** all 129 applications of the catalogue are here. 23 more entries, with IDs that start with X, come from the package descriptions in Part 1 of the source, because no single application covers them. That is 152 in all.
- The command line has its own document. This one names commands only as pointers.

**Biggest finding on availability:** the whole PDF part of Idrak (reading, drawing, writing, editing, signing) was missing from the packages Maswadda used until 24 December 2026. The new packages have it (`PdfDocument`); Maswadda does not use it yet.

| Label | Meaning |
|---|---|
| **Size S** | Estimate: about one adapter call plus small UI |
| **Size M** | Estimate: a new service plus UI |
| **Size L** | Estimate: a new subsystem or workflow |
| **available now** | In the Idrak packages Maswadda references (checked at `5d718ed6`) |
| **needs X** | In commit `5d718ed6`, but in Idrak package X, which Maswadda does not reference |
| **newer branch** | Not in `5d718ed6`; look for it in the packages used now, `c7fc4844` |
| **planned** | Not built in Idrak on either commit |
| **used / partly used / not used** | What Maswadda's code does today |
| **ID** | The ID in `applications.md` (for example RS1). IDs that start with X were added here |

- **Size** is the work to add the feature to Maswadda. It is not the size label in the source, which rates building a separate application.
- **Model** is the size class from the source: Tiny is under 100M parameters, Small is 0.1B to 1B, Medium is 1B to 8B, Large is over 8B. The source gives no memory figures. Use `idrak memory MODEL` for those.
- **File references** leave out the start of the path: `Ai.Idrak/X.cs:10` means `src/Maswadda.Ai.Idrak/X.cs`, line 10.
- **Families** that load now: Qwen2 and Qwen3 (with MoE), Llama, Mistral, Mixtral, Gemma 1 to 3, BERT, T5, mT5; vision: Qwen2-VL, Qwen2.5-VL, Gemma 3, LLaVA; speech: Whisper, VITS, OpenVoice, RNNoise.

| Availability | Features | | Maswadda today | Features |
|---|---|---|---|---|
| available now | 101 | | used | 30 |
| needs another package | 30 | | partly used | 24 |
| newer branch | 12 | | not used | 98 |
| planned | 9 | |  |  |

## 2. Feature tree

Each line reads: feature (ID) [size, availability, Maswadda today]. Sizes are estimates.

```text
Idrak AI features
├── Text and chat
│   ├── Chat
│   │   ├── Local chat assistant (TX1) [M, now, partly used]
│   │   ├── Model comparison workbench (TX5) [S, now, used]
│   │   ├── Faster chat with a draft model (speculative decoding) (TX9) [S, now, not used]
│   │   ├── Large-model chat on a modest machine (TX6) [S, now, partly used]
│   │   ├── Reasoning split and think switch (XT1) [S, now, partly used]
│   │   └── Prefix cache reuse and compact KV caches (XT2) [S, now, partly used]
│   ├── Writing
│   │   ├── Batch content generator (TX2) [M, now, not used]
│   │   ├── Summarise, rewrite or translate with T5 / mT5 (TX3) [M, now, not used]
│   │   └── Text continuation and writing aid (TX4) [S, now, not used]
│   ├── Understanding
│   │   ├── Zero-shot text classifier (TX7) [S, now, not used]
│   │   ├── Structured data extractor (text to JSON) (TX8) [M, now, partly used]
│   │   ├── Lenient JSON repair (XT3) [S, now, used]
│   │   └── Text metrics (XT4) [S, now, used]
│   └── Text tools
│       ├── Jinja templates (XT5) [S, now, used]
│       └── Typo-tolerant text matching (XT6) [S, now, used]
├── Search and RAG
│   ├── Answers
│   │   ├── Document Q&A with citations (RS1) [M, now, partly used]
│   │   └── PDF knowledge base (RS6) [L, newer branch, not used]
│   ├── Search
│   │   ├── Hybrid search (BM25 + vectors) (RS2) [S, now, used]
│   │   ├── Text chunking (XR1) [S, now, used]
│   │   ├── Saved index (XR2) [S, now, used]
│   │   └── Reranking with a cross-encoder (RS4) [M, now, not used]
│   └── Quality
│       ├── Custom embedding model trainer (RS3) [L, now, not used]
│       └── Retrieval quality check (RS5) [S, now, not used]
├── Agents and MCP
│   ├── Tools in chat
│   │   ├── Assistant that calls C# tools (AG1) [M, now, partly used]
│   │   ├── Local assistant connected to MCP servers (AG3) [M, now, partly used]
│   │   ├── Search tool for agents (XA1) [S, now, not used]
│   │   └── Web research helper (AG5) [M, now, partly used]
│   └── Servers
│       ├── MCP tool server (AG2) [S, now, used]
│       ├── Local models as MCP tools (AG6) [S, now, used]
│       └── Server-side agent API (AG4) [M, needs Idrak.AspNetCore, not used]
├── Code
│   ├── Writing code
│   │   ├── Code completion (fill-in-the-middle) (CD3) [S, now, used]
│   │   ├── Repository coding agent (CD1) [M, now, partly used]
│   │   └── Sandboxed build fixer (CD2) [L, needs Idrak.Reinforcement.Plugins, not used]
│   └── Measuring
│       ├── Coding benchmark runner (CD4) [L, needs Idrak.Reinforcement.Plugins, not used]
│       ├── Code dataset builder (CD5) [M, now, not used]
│       └── Prompt and tokenizer inspector (CD6) [S, now, partly used]
├── Vision and OCR
│   ├── Reading text
│   │   ├── Text-line OCR engine (VS4) [S, now, used]
│   │   ├── Page reader with a vision-language model (VS5) [M, now, not used]
│   │   ├── Describe or ask about an image (XV1) [M, now, not used]
│   │   └── Visual question-answering API (VS6) [M, needs Idrak.AspNetCore, not used]
│   ├── Finding things
│   │   ├── Mark and region reader (VS8) [M, now, partly used]
│   │   ├── Object detection (VS2) [L, now, partly used]
│   │   └── Semantic segmentation (VS3) [L, now, partly used]
│   └── Training
│       ├── Image classifier trainer (VS1) [M, now, not used]
│       └── Vision-language model from scratch (VS7) [L, now, not used]
├── Documents and PDF
│   ├── Reading
│   │   ├── PDF content extractor (DC1) [S, newer branch, not used]
│   │   ├── PDF page renderer (DC7) [S, newer branch, not used]
│   │   ├── Searchable PDF maker for scans (DC6) [M, newer branch, not used]
│   │   └── Office document reader (Word, Excel, PowerPoint) (PL4) [M, planned, not used]
│   ├── Editing
│   │   ├── PDF redaction (DC2) [M, newer branch, not used]
│   │   ├── PDF page organiser (DC3) [M, newer branch, not used]
│   │   └── PDF form filler (DC4) [L, newer branch, not used]
│   ├── Creating
│   │   └── Report and letter generator (DC8) [M, newer branch, not used]
│   └── Protecting
│       ├── PDF passwords and permissions (DC9) [S, newer branch, not used]
│       └── PDF signing and checking (DC5) [L, newer branch, not used]
├── Images, fonts and page generation
│   ├── Images
│   │   ├── Image batch processor (IM4) [S, now, used]
│   │   ├── Scan and paper effects (XI1) [S, now, used]
│   │   └── Ink and region isolation (XI2) [S, now, used]
│   ├── Text and fonts
│   │   ├── Multilingual text renderer (IM5) [S, now, used]
│   │   ├── Font checker and subsetter (IM2) [S, newer branch, partly used]
│   │   ├── Handwriting font maker (IM3) [L, newer branch, not used]
│   │   └── Typesetting check against HarfBuzz (PL6) [S, planned, not used]
│   ├── Page generation
│   │   ├── Synthetic OCR page generator (IM1) [M, now, not used]
│   │   └── Text corpus generator (IM6) [S, now, used]
│   └── Image generation
│       └── Text-to-image generator (PL1) [L, planned, not used]
├── Audio and speech
│   ├── Speech to text
│   │   ├── Recording transcriber (AU1) [S, now, used]
│   │   ├── Subtitles (SRT, VTT) (XS1) [S, now, used]
│   │   ├── Live captioning (AU2) [M, now, used]
│   │   ├── Speech recognition fine-tuning (AU6) [L, now, not used]
│   │   └── Small speech recogniser from scratch (AU9) [L, now, not used]
│   ├── Text to speech
│   │   ├── Read-aloud (AU3) [S, now, used]
│   │   ├── Streaming speech (XS2) [S, now, partly used]
│   │   ├── Consented voice cloning (AU4) [L, now, not used]
│   │   ├── Custom voice fine-tuning (AU5) [L, now, not used]
│   │   └── espeak-ng phonemes (XS3) [S, now, partly used]
│   ├── Sound cleanup
│   │   ├── Voice cleanup studio (AU7) [S, now, used]
│   │   └── Live microphone cleanup (XS4) [S, now, used]
│   ├── Sound tools
│   │   ├── Microphone and speaker access (XS5) [S, now, partly used]
│   │   ├── Codecs, resampling, MP3 writing (XS6) [S, now, used]
│   │   ├── Spectrogram features (XS7) [S, now, used]
│   │   └── Split and align recordings (AU8) [S, now, used]
│   ├── Conversation
│   │   ├── Voice assistant (AU10) [M, now, partly used]
│   │   └── Audio-language chat (AU11) [L, now, not used]
│   └── Generation
│       └── Sound and music generation (PL2) [L, planned, not used]
├── Video
│   └── Understanding
│       └── Video captioning and frame analysis (PL3) [L, planned, not used]
├── Training and fine-tuning
│   ├── Language models
│   │   ├── LoRA and DoRA fine-tuning studio (TR1) [L, now, not used]
│   │   ├── Load a trained adapter (XF1) [S, now, not used]
│   │   ├── Preference tuning (DPO, ORPO, SimPO) (TR2) [L, now, not used]
│   │   ├── Knowledge distillation (TR3) [L, now, not used]
│   │   └── Small language model from scratch (TR4) [L, now, not used]
│   ├── Vision
│   │   └── Vision-language fine-tuning (TR5) [L, now, not used]
│   ├── Tools
│   │   └── Training run tracker (TR6) [M, now, not used]
│   └── Datasets
│       ├── Dataset assembly pipeline (DS1) [M, now, not used]
│       ├── Chat-data converter and checker (DS2) [S, now, not used]
│       ├── Tokenizer and token-file builder (DS3) [M, now, not used]
│       ├── Dataset quality report (DS4) [S, now, not used]
│       ├── Annotation format converter (DS5) [S, now, not used]
│       └── Teacher-labelled data set (DS6) [M, now, not used]
├── Model building and classic ML
│   ├── Predictors
│   │   ├── Tabular predictor (ML1) [L, now, not used]
│   │   ├── Time-series forecaster (ML3) [L, now, not used]
│   │   ├── Text classifier on BERT (ML6) [L, now, not used]
│   │   └── Prediction microservice (ML2) [M, needs Idrak.AspNetCore, not used]
│   └── Learning
│       ├── Neural network teaching lab (ML4) [L, now, not used]
│       └── Network design advisor (ML5) [M, now, not used]
├── Reinforcement learning
│   ├── Labs
│   │   ├── Classic-control lab (RL1) [L, needs Idrak.Reinforcement + .Plugins, not used]
│   │   ├── Bandit simulator (RL7) [M, needs Idrak.Reinforcement + .Plugins, not used]
│   │   └── Custom simulation platform (RL5) [L, needs Idrak.Reinforcement, not used]
│   └── Language models
│       ├── Reasoning tuner with checkable rewards (RL2) [L, needs Idrak.Reinforcement, not used]
│       ├── Coding-agent trainer (RL3) [L, needs Idrak.Reinforcement + .Plugins, not used]
│       ├── Judge-model reward (RL4) [M, now, not used]
│       └── Tuning from user feedback (RL6) [L, needs Idrak.Reinforcement, not used]
├── Serving and APIs
│   ├── Servers
│   │   ├── OpenAI-compatible local server (SV1) [M, needs Idrak.AspNetCore, not used]
│   │   ├── Team model gateway (SV2) [L, needs Idrak.AspNetCore, not used]
│   │   ├── Browser chat page (SV3) [S, needs Idrak.Cli, not used]
│   │   ├── Embedding API (SV4) [M, needs Idrak.AspNetCore, not used]
│   │   └── Own ASP.NET Core app with the engine (SV5) [L, needs Idrak.AspNetCore, not used]
│   └── In-process
│       ├── Inference engine (XE1) [M, now, partly used]
│       ├── ONNX model serving (SV6) [M, needs Idrak.Onnx.Runtime, not used]
│       └── Guaranteed JSON by schema (SV7) [M, planned, not used]
├── Cluster and distributed
│   ├── Planning
│   │   ├── Cluster planner and simulator (CL1) [L, needs Idrak.Cluster + Idrak.Network, not used]
│   │   ├── Fault-tolerance testbed (CL4) [L, needs Idrak.Cluster, not used]
│   │   └── Link benchmark (CL5) [M, needs Idrak.Network + Idrak.Cluster, not used]
│   └── Running
│       ├── Multi-machine training (CL2) [L, needs Idrak.Network + Idrak.Cluster, not used]
│       ├── Pipeline-parallel pre-training (CL3) [L, needs Idrak.Network, not used]
│       └── Multi-host serving (CL6) [L, planned, not used]
├── Mobile and desktop apps
│   ├── Phone
│   │   ├── On-device chat app (MB1) [L, needs Idrak.Maui, not used]
│   │   ├── Offline voice notes (MB2) [L, needs Idrak.Maui, not used]
│   │   ├── Phone document scanner (MB3) [L, needs Idrak.Maui, not used]
│   │   ├── Read-aloud app (MB4) [L, needs Idrak.Maui, not used]
│   │   └── Field recorder with live cleanup (MB5) [L, needs Idrak.Maui, not used]
│   ├── Desktop
│   │   └── Desktop AI workbench (MB6) [L, needs Idrak.Maui + Idrak.Cli.Commands, not used]
│   ├── Apple
│   │   └── iPhone and Mac app (PL5) [L, planned, not used]
│   └── Shared
│       └── Shared application starter kit (PL7) [M, planned, not used]
├── Devices, speed and models
│   ├── Checking
│   │   ├── Device health checker (PF1) [S, now, partly used]
│   │   ├── Model memory planner (PF4) [S, now, used]
│   │   ├── CUDA, Vulkan and HIP devices (XD1) [S, now, used]
│   │   └── CPU and memory limits (XD2) [S, now, used]
│   ├── Measuring
│   │   ├── Model benchmark suite (PF2) [S, now, partly used]
│   │   ├── Profiler (PF3) [S, now, not used]
│   │   ├── Telemetry exporter (PF6) [S, now, partly used]
│   │   ├── Custom kernel kit (PF5) [L, now, not used]
│   │   └── Android device bring-up (PF7) [M, needs Idrak.Cli.Commands, not used]
│   └── Model files
│       ├── Model cache manager (IX3) [S, now, used]
│       ├── Model format converter (IX2) [S, now, partly used]
│       ├── ONNX converter (IX1) [M, now, not used]
│       ├── Deployment packager (IX4) [S, now, not used]
│       └── Checkpoint diff (IX5) [S, now, not used]
└── Extending Idrak
    ├── Plug-ins
    │   ├── New model family (EX1) [L, now, not used]
    │   ├── Audio or image step plug-in (EX3) [S, now, not used]
    │   ├── Data source or format plug-in (EX5) [S, now, not used]
    │   └── New device backend (EX4) [L, now, not used]
    └── Testing
        └── Conformance suite (EX2) [S, needs Idrak.Abstraction.Testing, not used]
```

## 3. Details by category

"Model" is the model size class the Idrak docs give, not a measured memory figure. See the legend.

### 3.1 Text and chat

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| TX1 | Local chat assistant | Private chat, streamed, with history, files and images in a message | `PretrainedModelExtensions`, `ChatGenerator`, `Conversation` / `idrak chat` | Small to Medium | M | now | partly used (`Ai.Idrak/IdrakSpatialConversationService.cs:114`) | "Continue the thread" uses `Conversation.StreamAsync` and shows the answer while it is written. Missing: a chat panel over a pad, and files and images in a message. |
| TX5 | Model comparison workbench | Same prompt on two models or settings, side by side | `ChatGenerator`, `PretrainedModel` / `idrak compare` | Small to Medium | S | now | used (`Ai.Idrak/Arena/IdrakModelRunner.cs:16`) | Already covered by the Model Arena. |
| TX9 | Faster chat with a draft model (speculative decoding) | A small model drafts tokens, the large one checks them; same answers, more speed | `GenerationOptions` (`Draft`, `DraftTokens`), `IDraftModel`, `SpeculativeDecoding` / API only | Small to Large (two sizes of one family) | S | now | not used | Qwen3-0.6B could draft for Qwen3-8B; both are already in Maswadda's model list. Helps only the Standard and Large tiers. |
| TX6 | Large-model chat on a modest machine | Splits layers between GPU and CPU; keeps cold MoE experts in host memory | `PretrainedOptions` (`WeightPlacement`, `ExpertPlacement`), `ModelMemory` / `idrak memory`, `idrak run`, `idrak serve` | Medium to Large | S | now; expert offload on CUDA and HIP only | partly used (`Ai.Idrak/IdrakModelHost.cs:122`) | Layer split is used (Idrak decides). Mixture-of-experts offload is not offered; useful only on big machines. |
| XT1 | Reasoning split and think switch | Separates reasoning, answer and tool calls while streaming | `ChatGenerator`, `ChatRequest` / `idrak chat --think` | same as chat | S | now | partly used (`Ai.Idrak/IdrakSpatialConversationService.cs:118`) | Used for thread replies. Other features turn thinking off and strip the tags themselves. |
| XT2 | Prefix cache reuse and compact KV caches | Reuses the shared start of a prompt; int8, float16 or bfloat16 caches | `TextGenerator` (`KeepCache`), `KeyValueLayouts`, `KeyValuePages` / `idrak chat` | none extra | S | now | partly used (`Ai.Idrak/IdrakSpatialConversationService.cs:97`) | Compact caches are used everywhere. Prefix reuse is on for branch replies and code completion only. One-off calls (`Ai.Idrak/Core/IdrakChat.cs:44`, `Ai.Idrak/Core/IdrakFim.cs:46`) release the cache on purpose: it would hold about 121 MB while idle (Qwen3-0.6B, 2,048 tokens). |
| TX2 | Batch content generator | Answers many prompts at once in one decoding batch | `ChatGenerator` (`StreamBatch`), `TextGenerator` (`GenerateBatch`) / `idrak batch` | Small to Medium | M | now | not used | Tag, title or summarise a whole pad in one pass instead of one card at a time. |
| TX3 | Summarise, rewrite or translate with T5 / mT5 | Encoder-decoder model with beam search | `PretrainedSeq2SeqModel`, `Seq2SeqGenerator`, `BeamSearch` / `idrak run --beams` | Small | M | now | not used (`Ai.Idrak/Core/ModelClassifier.cs:124`) | Maswadda refuses these models on purpose. A small translation model might beat a 0.6B chat model for Arabic and English, but this needs a test. |
| TX4 | Text continuation and writing aid | Continues a draft as written, without a chat template | `TextGenerator` (`Stream`) / `idrak complete` | Small to Medium | S | now | not used | "Continue writing" in a text card was tried on 24 December 2026 and left out. With Qwen3-0.6B, one sentence per note, 5 of 10 new notes got a usable sentence: 4 of 5 in English, 1 of 5 in Arabic. Try again with a stronger model. |
| TX7 | Zero-shot text classifier | Scores each label as the answer; nothing is generated, and the result is always one of the labels | `AnswerScorer` (`Choose`), `ChatEvaluation` / `idrak tune evaluate --choices` | Small to Medium | S | now | not used (`Ai.Idrak/IdrakCardClassifierService.cs:57`) | Tried for auto-tag on 24 December 2026, and it was worse: 8 of 20 cards right against 12 with JSON (Qwen3-0.6B), 15 against 18 (Qwen3-1.7B). Test again with a larger or tuned model. |
| TX8 | Structured data extractor (text to JSON) | Pulls fields out of text as JSON and checks them against a schema | `ChatGenerator`, `JsonRepairs` / `idrak run --schema` | Small to Medium | M | now; the schema check lives in the CLI; the library part is the JSON repair | partly used (`Ai.Idrak/IdrakSpatialConversationService.cs:195`) | Used for mind maps and tags. Not used to turn a note into a table, contact or reminder card, which would be a good fit. |
| XT3 | Lenient JSON repair | Fixes almost-valid JSON from a model | `JsonRepairs` / `idrak run --schema` | None | S | now | used (`Ai.Idrak/Extras/IdrakTextToolsService.cs:323`) | In use, also as "Repair JSON" on code cards. |
| XT4 | Text metrics | Exact match, word F1, WER, CER, number, contains | `TuningMetrics` / `idrak tune evaluate` | None | S | now | used (`Ai.Idrak/Arena/IdrakTextMetrics.cs:50`) | In use in the Model Arena. |
| XT5 | Jinja templates | Runs models' own chat templates, or any Jinja template, with limits | `JinjaTemplate`, `JinjaChatTemplate` / `idrak template` | None | S | now | used (`Ai.Idrak/Extras/IdrakTextToolsService.cs:370`) | In use for template cards. |
| XT6 | Typo-tolerant text matching | Finds the best near match of a phrase inside a text | `TextMatchers` / API only | None | S | now | used (`Ai.Idrak/Extras/IdrakTextSearchService.cs:209`) | In use in card search. |

### 3.2 Search and RAG

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| RS1 | Document Q&A with citations | Finds passages, asks the chat model, returns the answer with `[n]` citations | `Rag`, `RagPipeline`, `RetrievalIndex`, `Chunker` / `idrak rag ask`, `idrak rag index` | Small to Medium | M | now | partly used (`Ai.Idrak/IdrakCitedAnswerService.cs:47`) | Web research answers from its pages with it. The card index exists, but nothing answers from it. "Ask my pads" with clickable source cards is on the roadmap and needs no new model. |
| RS6 | PDF knowledge base | Indexes PDFs and answers with page citations | `DocumentFiles`, `IDocument`, `Chunker`, `Rag` / `idrak rag index` (text files only) | Small to Medium | L | newer branch; retrieval is available now; the PDF reader is not | not used | Answers from PDF cards with a page number. Wait for the PDF reader. |
| RS2 | Hybrid search (BM25 + vectors) | Merges keyword and meaning search by reciprocal rank | `RetrievalIndexBuilder`, `TextEncoder`, `InMemoryVectorStore` / `idrak rag search` | Tiny to Small | S | now; the HTTP endpoint would need Idrak.AspNetCore; Maswadda does not need it | used (`Ai.Idrak/Search/HybridSearchIndex.cs:227`) | In use in Quick Open. |
| XR1 | Text chunking | Splits long text into overlapping word or sentence chunks | `Chunker` / `idrak rag index --chunk` | None | S | now | used (`Ai.Idrak/Search/HybridSearchIndex.cs:199`) | In use: cards are split into passages of 60 words that fit the 256 tokens the embedder reads, and each card is returned once. |
| XR2 | Saved index | Saves and loads the keyword and vector index as one file | `RetrievalIndex` (`Save`, `Load`), `VectorIndex` / `idrak rag index -o` | None | S | now | used (`Ai.Idrak/Search/SearchIndexFile.cs:53`) | In use: only new and changed text is embedded after a restart. `RetrievalIndex` does not write the vectors of a leased embedder, so `VectorIndex` saves them in the same file, `search-index.idx` in the data folder. |
| RS4 | Reranking with a cross-encoder | Reads the query and each result together and reorders them | `CrossEncoder`, `IReranker`, `RagBuilder` / API only | Tiny to Small (BERT) | M | now; no loader by model name; wrap a BERT classifier by hand | not used | Better top results and better RAG answers. Needs an Arabic-capable BERT reranker; none was checked. |
| RS3 | Custom embedding model trainer | Trains a sentence encoder on your own question and passage pairs | `TextEncoder` (`Train`) / `idrak rag eval` (measures only) | Tiny to Small | L | now | not used | Little benefit for a personal app: it needs many good pairs. |
| RS5 | Retrieval quality check | Measures how often search finds the right passage | `RetrievalIndex` / `idrak rag eval` | None to Small | S | now | not used | Useful for developers: shows whether chunking or reranking really helps before shipping. |

### 3.3 Agents and MCP

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| AG1 | Assistant that calls C# tools | The model calls your methods; arguments checked, approvals and timeouts included | `Tool`, `ToolRegistry`, `ToolProviders`, `Conversation` (`Tools`, `MaxToolRounds`) / `idrak chat --tools`, `idrak tools test` | Small to Medium | M | now | partly used (`Ai.Idrak/IdrakMcpToolHubService.cs:97`) | Maswadda has the tools and the registry, but its local model never receives them. "Ask Maswadda" was tested with its board commands as tools and planned worse with Qwen3-0.6B and 1.7B (9 of 68 right against 16), so it keeps asking for JSON. |
| AG3 | Local assistant connected to MCP servers | A local model uses tools from several MCP servers | `McpTools`, `McpToolSource`, `Conversation` / `idrak chat --mcp` | Small to Medium | M | now | partly used (`Ai.Idrak/IdrakMcpToolHubService.cs:37`) | Servers connect, but the user runs the tools. Passing them to the conversation closes the gap. |
| XA1 | Search tool for agents | Offers a retrieval index to the model as a tool | `RetrievalTools` (`Search`) / API only | None | S | now | not used | The quickest way to let "Ask Maswadda" look things up in all pads. |
| AG5 | Web research helper | Fetches allowed pages, indexes them, answers with links | `WebTools` (`Fetch`), `RetrievalTools`, `RetrievalIndex` / API only | Small to Medium | M | now | partly used (`Ai.Idrak/IdrakMcpToolHubService.cs:98`) | Search and page fetch exist. The answer comes from the fetched pages through `Rag`, with `[n]` citations; without a chat model the user gets a digest of the pages. |
| AG2 | MCP tool server | Serves C# tools to any MCP client over stdio or HTTP | `McpHost`, `McpTools` (`ServerTools`) / `idrak mcp serve` | None | S | now | used (`Ai.Idrak/Mcp/IdrakMcpServerHost.cs:78`) | In use: Maswadda is an MCP server. |
| AG6 | Local models as MCP tools | Offers generate, chat and embed to other assistants | `McpTools` (`ModelTools`), `InferenceEngine` / `idrak serve --mcp` | Small to Medium | S | now | used (`Application/Mcp/Tools/ModelStatusRepoTools.cs:41`) | Done with Maswadda's own `maswadda_model` tool, not Idrak's `ModelTools`. |
| AG4 | Server-side agent API | HTTP chat endpoint where the server runs the tools | `MapChatApi`, `ToolExecution`, `ChatTools` / `idrak serve --tools` | Small to Medium | M | needs Idrak.AspNetCore | not used | No real benefit for a desktop app. MCP covers the need. |

### 3.4 Code

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| CD3 | Code completion (fill-in-the-middle) | Fills code between a prefix and a suffix | `FillInMiddleFormats`, `TextGenerator` / API only | Small to Medium | S | now | used (`Ai.Idrak/Core/IdrakFim.cs:15`) | In use in code cards. |
| CD1 | Repository coding agent | Reads, searches, edits and tests code inside one folder | `CodingAgent`, `CodingTools`, `WritePolicies`, `ProcessCommandSandbox` / `idrak agent` | Medium to Large | M | now | partly used (`Ai.Idrak/Mcp/IdrakRepoCommandRunner.cs:12`) | The command rules and the file list (`Ai.Idrak/IdrakRepoFileList.cs:22`) are used. Maswadda's own sandbox runs the commands, because `ProcessCommandSandbox` has weaker limits (see "Command sandbox" in the command-line document). The staged writer and test writer are Maswadda's own. `CodingAgent` could be a third executor. |
| CD2 | Sandboxed build fixer | Runs the agent in a Docker or Podman container; keeps the fix only if tests pass | `ContainerSandbox`, `CodingVerifier`, `CodingAgent` / `idrak agent --sandbox container` | Medium to Large | L | needs Idrak.Reinforcement.Plugins | not used | Small benefit: Maswadda already has its own sandbox and isolated workspaces. |
| CD4 | Coding benchmark runner | Scores a model on coding tasks with hidden tests | `CodingSuite`, `CodingTask`, `CodingVerifier` / `idrak data code` (makes the tasks) | Medium to Large | L | needs Idrak.Reinforcement.Plugins | not used | Would give the Arena a real "does the code pass" score. Developer use only. |
| CD5 | Code dataset builder | Turns a repository into training text and proven tasks | `CodeExtractor`, `CSharpTaskFamilies` / `idrak data code` | None | M | now; proving the tasks needs Idrak.Reinforcement.Plugins | not used | No direct benefit in the app. |
| CD6 | Prompt and tokenizer inspector | Shows the rendered prompt and the tokens | `JinjaChatTemplate`, `PretrainedTokenizers` / `idrak template`, `idrak tokenize` | None (tokenizer only) | S | now | partly used (`Ai.Idrak/IdrakTokenCounterService.cs:10`) | Token counting is used. A "show the real prompt" view would help debug the prompts. |

### 3.5 Vision and OCR

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| VS4 | Text-line OCR engine | Cuts a page into lines and reads each with a small CRNN, right to left or left to right | `TextLineSegmenters`, `ModelLineReader`, `CrnnRecognizer`, `CtcDecoders` / `idrak predict`, `idrak train --task line-recognition` | Tiny | S | now | used (`Ai.Idrak/Core/CrnnLineOcr.cs:88`) | In use for image OCR. A user-trained model for a handwriting style is possible but large work. |
| VS5 | Page reader with a vision-language model | Reads a photo or scan as text, or answers with fields as JSON | `ImageReader`, `VisionPlugins`, `ImagePreprocessor` / `idrak chat --image`, `idrak run --image` | Medium (1B to 8B) | M | now | not used (`Ai.Idrak/Core/ModelClassifier.cs:99`) | Refused by policy today. As an opt-in for Standard and Large it would read handwriting, tables and complex pages that the 3 MB line reader cannot. |
| XV1 | Describe or ask about an image | Image parts in a normal chat message | `ChatImages`, `ChatGenerator` / `idrak chat --image` | Medium (1B to 8B) | M | now | not used (`Ai.Idrak/Core/ModelClassifier.cs:99`) | Captions make image cards searchable; users can ask questions about a screenshot. Shares the model with VS5. |
| VS6 | Visual question-answering API | OpenAI-style HTTP endpoint for images | `MapCompletionsApi`, `ImageInputOptions` / `idrak serve --max-images` | Medium | M | needs Idrak.AspNetCore | not used | No benefit over calling the model in-process. |
| VS8 | Mark and region reader | Finds and classifies marks in fixed regions, in batches | `ConnectedComponents`, `Foreground`, `ContentFrame`, `RegionClassifier` / `idrak train` | Tiny | M | now | partly used (`Ai.Idrak/IdrakSpatialVisionService.cs:382`) | Region finding is used. The classifier is wired but no classifier model exists. A trained tick-box reader could turn a photographed list into tasks. |
| VS2 | Object detection | Trains and runs a detector on COCO, YOLO or VOC data | `ModelDetector`, `BoxMatchers`, `NonMaxSuppression` / `idrak train --metric coco` | Tiny to Small | L | now; no ready model family and no trainable head | partly used (`Ai.Idrak/IdrakSpatialVisionService.cs:534`) | Only the helper parts are used. No benefit until Idrak has a detector family. |
| VS3 | Semantic segmentation | Labels every pixel, for example to remove a background | `ModelSegmenter`, `SegmentationMask` / `idrak train --loss dice`, `idrak predict` | Tiny | L | now; no ready model family | partly used (`Ai.Idrak/IdrakSpatialVisionService.cs:534`) | The subject cut-out is wired for a model but runs on its non-AI path. A small trained model would improve it. |
| VS1 | Image classifier trainer | Trains a classifier from folders of images | `ImageFolderSource`, `Trainer`, `ModelPackage` / `idrak train`, `idrak predict` | Tiny | M | now | not used | Low: auto-tagging images (receipt, whiteboard, screenshot) would need a training set. |
| VS7 | Vision-language model from scratch | Builds and trains a new vision-language model | `IdrakVisionFamily`, `Pretrainer` / `idrak create init --vision`, `idrak pretrain` | Small to Medium | L | now | not used | None: research work. |

### 3.6 Documents and PDF

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| DC1 | PDF content extractor | Text in reading order, images, attachments, form values, bookmarks; encrypted and damaged files | `DocumentFiles`, `IDocument`, `DocumentPage` / `idrak bench documents` (newer branch) | None | S | newer branch | not used | Text from PDF cards, which Maswadda no longer reads: its own 632-line reader was removed on 24 December 2026. |
| DC7 | PDF page renderer | Draws any page to an image at any DPI | `IDocument` (`DrawPage`), `DocumentDrawOptions`, `CoverageDocumentDrawer` / `idrak bench documents` (newer branch) | None | S | newer branch | not used | PDF thumbnails on cards, and OCR of scanned PDFs, which Maswadda does not do. |
| DC6 | Searchable PDF maker for scans | Adds a hidden OCR text layer to a scan | `PdfWriter`, `DocumentTextMode`, `TextLineSegmenters`, `ImageReader` / `idrak predict` (reads lines) | Tiny or Medium | M | newer branch; the OCR half is available now | not used | Save a photographed page as a searchable PDF. |
| PL4 | Office document reader (Word, Excel, PowerPoint) | Office files in the same document model as PDF | Idrak.Data.Plugins (reserved, no types) | None | M | planned; Idrak.Data.Plugins is an empty reserved package | not used | Text and preview of Office file cards. Wait for Idrak. |
| DC2 | PDF redaction | Really removes text, drawings and pixels under an area | `IDocumentEditor`, `DocumentRedactions` / `idrak data redact` (newer branch) | None | M | newer branch | not used | Safe sharing of PDF cards. Occasional use. |
| DC3 | PDF page organiser | Merge, split, reorder, rotate, stamp | `PdfWriter`, `IDocumentEditor` / API only | None | M | newer branch | not used | Merge several PDF cards, or stamp page numbers. |
| DC4 | PDF form filler | Fills, adds and flattens fields in any script | `IDocumentEditor`, `DocumentField`, `ShapedTextSetter` / API only | None | L | newer branch | not used | Low for a notes app. |
| DC8 | Report and letter generator | Writes PDFs with laid-out text, shapes and images | `PdfWriter`, `TextLayout`, `DocumentShapes` / API only | None | M | newer branch; text layout is available now | not used | Export a pad to a real PDF with selectable Arabic text. Today the export is an image. |
| DC9 | PDF passwords and permissions | Encrypts with AES-256 or removes encryption | `IDocumentEditor`, `DocumentEncryption` / API only | None | S | newer branch | not used | Password on an exported pad; needs PDF export first. |
| DC5 | PDF signing and checking | PAdES signatures and certificate checks | `IDocumentEditor`, `DocumentSignature`, `ISignatureService` / `idrak bench documents` (newer branch) | None | L | newer branch | not used | No real benefit. |

### 3.7 Images, fonts and page generation

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| IM4 | Image batch processor | Resize, contrast, sharpen, binarise, recompress; 19 named transforms | `PillowImageOps`, `ImageTransformPipeline`, `ImageCodecs` / API only | None | S | now; `ImageFileFormats` in the docs is a newer name | used (`Ai.Idrak/IdrakImageService.cs:152`) | In use for compaction and enhancement. |
| XI1 | Scan and paper effects | About sixty seeded effects (folds, noise, fax, photocopy) | `ImageTransforms`, `ImageTransformPipeline` / `idrak data synth --scan` | None | S | now | used (`Ai.Idrak/IdrakBoardRasterizerService.cs:209`) | In use for the paper-style export. |
| XI2 | Ink and region isolation | Separates ink from paper and finds connected shapes; deskews pages | `Foreground`, `ConnectedComponents`, `TextLineSegmenters` / API only | None | S | now | used (`Ai.Idrak/IdrakSpatialVisionService.cs:164`) | In use for ink cut-out and page straightening. |
| IM5 | Multilingual text renderer | Shaped, bidirectional Arabic and Latin text drawn to an image | `TextLayout`, `TextRenderer`, `Bidi`, `CoverageRasterizer` / API only | None | S | now; `FontFiles` in the docs is a newer name; now it is `FontFormats` | used (`Ai.Idrak/Extras/IdrakTextImage.cs:98`) | In use for stickers and board export, whose cards and arrows are also drawn by `CoverageRasterizer`. |
| IM2 | Font checker and subsetter | Finds missing characters; writes small TrueType or WOFF fonts | `FontFiles`, `TrueTypeWriter`, `WoffWriter` / `idrak data fonts` (checking works now) | None | S | newer branch; checking is available now; writing fonts is not, and WOFF needs Idrak.Imaging.Plugins | partly used (`Ai.Idrak/Extras/IdrakTextImage.cs:71`) | Font preview is used. "This font lacks Arabic letters" is a cheap addition now. |
| IM3 | Handwriting font maker | Builds a font from scanned handwriting | `LibraryFontMakers`, `MadeFontFaceBuilder`, `TrueTypeWriter` / API only | None | L | newer branch | not used | A fun extra: notes in your own hand. Letters must be cut and labelled by the app. |
| PL6 | Typesetting check against HarfBuzz | A second text shaper to compare with | Idrak.HarfBuzz (reserved, no types) / `idrak data fonts --harfbuzz` | None | S | planned; Idrak.HarfBuzz is an empty reserved package | not used | None for users. |
| IM1 | Synthetic OCR page generator | Draws text as realistic scanned pages with the text as the answer | `SyntheticPages`, `RandomText` / `idrak data synth`, `idrak data text` | None | M | now; PDF output is on the newer branch only | not used | Only useful to train an OCR model. |
| IM6 | Text corpus generator | Random English or Arabic documents, lines or words | `RandomText`, `RandomTextSources` / `idrak data text` | None | S | now | used (`Ai.Idrak/Extras/IdrakTextToolsService.cs:387`) | In use for placeholder text. |
| PL1 | Text-to-image generator | Images from a text prompt by diffusion | Idrak.Diffusion (reserved, no types) | Small to Medium | L | planned; Idrak.Diffusion is an empty reserved package | not used | Illustrations on cards. Wait for Idrak. |

### 3.8 Audio and speech

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| AU1 | Recording transcriber | Text and subtitles from WAV, FLAC and MP3; also translates speech to English | `SpeechModels`, `ISpeechRecognizer`, `TranscriptionOptions` / `idrak transcribe` | Tiny to Medium (Whisper) | S | now | used (`Ai.Idrak/IdrakAudioTranscriptionService.cs:71`) | In use, with the no-speech check. Tested on 24 December 2026 and left out: the translate task (whisper-tiny and whisper-base invent the English), a prompt with pad and card titles (whisper-tiny writes it into noise), and cleaning the sound first (more wrong words). Beam search is unused (always 1). |
| XS1 | Subtitles (SRT, VTT) | Timed text files from a transcript | `Subtitles` / `idrak transcribe --format vtt` | none extra | S | now | used (`Ai.Idrak/IdrakSpatialAudioService.cs:247`, `Ai.Idrak/Extras/IdrakSubtitleWriter.cs:16`) | In use for recordings and the narrated tour. |
| AU2 | Live captioning | Words appear while you speak; settled and uncertain words kept apart | `LiveTranscriber`, `LiveTranscriptionOptions`, `LiveCommitPolicies` / `idrak transcribe --live` | Tiny to Small | M | now | used (`Ai.Idrak/Voice/IdrakLiveTranscriber.cs`) | Already used for dictation, voice commands and live cards. Showing the uncertain words in another colour would be a small addition. |
| AU6 | Speech recognition fine-tuning | Adapts Whisper to an accent or vocabulary | `SpeechTrainer`, `WhisperRecognizer` / `idrak pretrain --data --audio` | Tiny to Small | L | now | not used | Could help Arabic dialects, but needs hours of recordings. Do it outside the app. |
| AU9 | Small speech recogniser from scratch | A tiny model for a fixed set of words | `SpeechTrainer`, `IdrakAudioFamily` / `idrak create init --audio ctc`, `idrak pretrain` | Tiny | L | now | not used | Low: Whisper already handles voice commands. |
| AU3 | Read-aloud | Speaks text with VITS voices to WAV or MP3 | `SpeechSynthesisModels`, `ISpeechSynthesizer`, `UromanArabicRomanizer` / `idrak speak` | Tiny (MMS-TTS voices) | S | now | used (`Ai.Idrak/IdrakSpatialAudioService.cs:294`, `Ai.Idrak/Voice/IdrakReadAloud.cs`) | In use. The Arabic and English MMS voices are in the download list; their licence is CC-BY-NC 4.0 (non-commercial). A voice stays loaded between reads (`ModelHost`, `Ai.Idrak/Voice/IdrakVoiceHost.cs`). |
| XS2 | Streaming speech | Plays each sentence as soon as it is ready | `ISpeechSynthesizer` (`SpeakStream`), `AudioPlaybacks` / `idrak speak` | same as read-aloud | S | now | partly used: the flashcard quiz (`Ai.Idrak/Voice/IdrakReadAloud.cs:43`), not the narrated tour (`App/Voice/SpeechPlaybackService.cs:218`) | The tour needs pause and resume, which `AudioPlaybacks` does not have, so it still waits for the full audio of a card. |
| AU4 | Consented voice cloning | Speaks in a person's voice from a few clips, with a consent record | `FolderVoiceStore`, `VoiceConsent`, `VoicedSynthesizer`, `OpenVoiceFamily` / `idrak voice add`, `idrak speak --voice` | Tiny to Small | L | now | not used | Narrated tours in the user's own voice. Nice to have; the consent flow is real work. |
| AU5 | Custom voice fine-tuning | Trains a VITS voice on minutes of one speaker | `AdversarialSynthesisTrainer` / `idrak voice train` | Tiny | L | now | not used | Low. Better done with the CLI and the result linked as a model. |
| XS3 | espeak-ng phonemes | Phonemes for voices that need them | `EspeakNgPlugin` / `idrak speak` | None (outside program) | S | now | partly used (`Ai.Idrak/Extras/IdrakDeviceFitServices.cs:448`) | AI Doctor only checks for it. More English voices would work with it. |
| AU7 | Voice cleanup studio | 30 processors in a chain, loudness targets, RNNoise | `AudioPipeline`, `AudioProcessors`, `RnNoisePlugin` / `idrak audio process`, `idrak audio processors` | None to Tiny | S | now | used (`Ai.Idrak/Extras/IdrakAudioToolsService.cs:58`) | In use for mastering presets and noise removal. |
| XS4 | Live microphone cleanup | Runs live processors on the microphone | `AudioPipeline`, `ILiveAudioProcessor` / `idrak transcribe --live --audio-clean` | None to Tiny | S | now | used (`Ai.Idrak/Extras/IdrakAudioToolsService.cs:94`) | In use for the recorder. |
| XS5 | Microphone and speaker access | Records and plays through the system's devices | `AudioCaptures`, `AudioPlaybacks` / `idrak transcribe --live` | None | S | now | partly used: the microphone, with a choice in Settings (`Ai.Idrak/Voice/IdrakMicrophoneCapture.cs`), and the quiz's read-aloud (`Ai.Idrak/Voice/IdrakReadAloud.cs`), not the narrated tour | Idrak's playback has no pause, so the tour plays with Windows' `MediaPlayer`. |
| XS6 | Codecs, resampling, MP3 writing | Reads WAV, FLAC, MP3; writes WAV and MP3 | `AudioCodecs`, `AudioEncoders`, `Resampler` / `idrak data audio` | None | S | now | used (`Ai.Idrak/IdrakAudioProcessingService.cs:70`) | In use, also for the waveform bars on audio cards. |
| XS7 | Spectrogram features | Mel and power spectra of a recording | `LogMelFeatures`, `Stft`, `MelFilterbank` / `idrak data mel` | None | S | now | used (`Ai.Idrak/Extras/IdrakSpectrogramService.cs:62`) | In use for the spectrogram view. |
| AU8 | Split and align recordings | Splits by silence; aligns words to sound with a CTC model | `AudioSplitters`, `SpeechAlignments`, `CtcAlignment` / `idrak data audio`, `idrak data mel` | None to Tiny | S | now | used (`Ai.Idrak/IdrakSpatialAudioService.cs:77`, `:443`) | Both are used. Exact word alignment needs a CTC model, and none is offered, so timing is usually estimated. |
| AU10 | Voice assistant | Listens, answers with a chat model, and speaks | `LiveTranscriber`, `Conversation`, `AudioPlaybacks` / API only | Tiny to Medium | M | now | partly used (`Ai.Idrak/Voice/IdrakLiveTranscriber.cs`) | Dictation, commands and read-aloud exist as separate features. Joining them gives hands-free "Ask Maswadda". |
| AU11 | Audio-language chat | Questions about a sound recording | `ChatAudioParts`, `IdrakAudioLanguageFamily` / `idrak chat --audio` | Small to Medium | L | now; no ready model: you must train it | not used | None now. Transcribe first, then ask the chat model. |
| PL2 | Sound and music generation | Sound effects or music from a description | Idrak.Diffusion (reserved, no types) | Small to Medium | L | planned; Idrak.Diffusion is an empty reserved package | not used | None planned. |

### 3.9 Video

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| PL3 | Video captioning and frame analysis | Describes a video by reading sampled frames | Idrak.Video (reserved, no types) | Medium | L | planned; Idrak.Video is an empty reserved package; the image half (VS5) exists | not used | Captions for video cards. Frames could come from another tool, but that is outside Idrak. |

### 3.10 Training and fine-tuning

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| TR1 | LoRA and DoRA fine-tuning studio | Teaches a chat model a tone or task from examples, then tests and exports it | `FineTuner`, `FineTuningOptions`, `ConversationTuning` / `idrak tune train`, `idrak tune evaluate` | Small to Medium | L | now | not used | A small model tuned for Arabic titles, tags and summaries could lift the Tiny tier. Train with the CLI, ship the result. |
| XF1 | Load a trained adapter | Loads a LoRA or DoRA adapter onto a base model, or merges it at load | `PretrainedModel` (`LoadAdapter`), `PretrainedOptions` (`MergeAdapter`) / `idrak chat --adapter`, `idrak merge` | small file beside the base model | S | now | not used | The cheap half of TR1: let the user link an adapter to the chat model. |
| TR2 | Preference tuning (DPO, ORPO, SimPO) | Learns from a chosen and a rejected answer | `FineTuningLosses`, `PreferencePair` / `idrak tune train --loss dpo` | Small to Medium | L | now | not used | Apply and Discard clicks, and Arena votes, are natural preference data. Long-term idea. |
| TR3 | Knowledge distillation | Trains a small model to imitate a large one | `DistillationTeachers`, `TeacherData`, `OnPolicyDistiller` / `idrak distill` | Small to Large | L | now | not used | Same goal as TR1. Developer work, not an app feature. |
| TR4 | Small language model from scratch | Own tokenizer, own model, own corpus | `Pretrainer`, `TokenizerTrainers`, `DecoderSpec` / `idrak create`, `idrak pretrain` | Tiny to Small | L | now | not used | None. |
| TR5 | Vision-language fine-tuning | Teaches a vision model your page layouts | `ConversationTuning`, `TuningImages` / `idrak tune`, `idrak tune init` | Medium | L | now; the `TextFeatureCaches` type in the docs is newer | not used | None in the app. |
| TR6 | Training run tracker | Lists and compares runs; draws the network | `TrainingHistory`, `SettingAdvisors` / `idrak runs compare`, `idrak viz` | None to Medium | M | now | not used | None unless Maswadda trains models. |
| DS1 | Dataset assembly pipeline | Builds data sets from Hugging Face, GitHub, Kaggle, Zenodo, web and files | `DatasetSpec`, `DatasetRows`, `DatasetRecipe` / `idrak data build`, `idrak data mix` | None | M | now | not used | Low. Its Parquet, CSV and JSON Lines readers could preview large data files in a data card. |
| DS2 | Chat-data converter and checker | Converts Alpaca, ShareGPT and message layouts | `ChatRows` / `idrak data convert`, `idrak data validate` | None | S | now | not used | Only as a helper if pads are exported as training data. |
| DS3 | Tokenizer and token-file builder | Trains BPE, Unigram or WordPiece tokenizers | `TokenizerTrainers`, `TokenFileWriter` / `idrak data tokenizer`, `idrak data tokens` | None | M | now | not used | None. |
| DS4 | Dataset quality report | Token lengths, duplicates, near-duplicates, balance | `DatasetRows`, `Dataset` (`DeduplicateWithReport`) / `idrak data stats`, `idrak data dedupe` | None | S | now | not used (`Application/CanvasIntelligence/DuplicateFinderService.cs:8`) | Maswadda finds duplicate cards with its own code. That code also merges cards, so replacing it gains little. |
| DS5 | Annotation format converter | COCO, YOLO and VOC labels | `AnnotationFormats` / API only | None | S | now | not used | None. |
| DS6 | Teacher-labelled data set | A large model writes the training answers | `TeacherData`, `TeacherLogitsWriter` / `idrak distill --generate` | Medium to Large | M | now | not used | Only as a step of TR1 or TR3. |

### 3.11 Model building and classic ML

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| ML1 | Tabular predictor | Trains a model from a spreadsheet and predicts new rows | `NetworkBuilder`, `Trainer`, `Dataset`, `Predictor` / `idrak suggest`, `idrak train`, `idrak predict` | Tiny | L | now | not used | "Predict this column" on a data table card. Interesting but niche. |
| ML3 | Time-series forecaster | Forecasts a series with LSTM, GRU or attention | `NetworkBuilder`, `Trainer`, `NpySource` / `idrak train` | Tiny | L | now | not used | Niche: a forecast line on a data card. |
| ML6 | Text classifier on BERT | Small, fast classifier for many texts | `PretrainedEncoderModel`, `EncoderHeads` / API only | Tiny to Small | L | now | not used | Faster auto-tag than a chat model, but needs labelled cards. Try TX7 first. |
| ML2 | Prediction microservice | Serves a trained model over HTTP | `MapPredictor`, `InferenceEngine` / `idrak new webapi` | Tiny | M | needs Idrak.AspNetCore | not used | None. |
| ML4 | Neural network teaching lab | Trains small demo networks and explains them | `Architectures`, `Trainer` / `idrak demo`, `idrak explain` | Tiny | L | now | not used | None. |
| ML5 | Network design advisor | Suggests a network and settings for a data set | `NetworkBuilder`, `SettingAdvisors` / `idrak suggest` | Tiny to Small | M | now | not used | Only together with ML1. |

### 3.12 Reinforcement learning

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| RL1 | Classic-control lab | Cart-pole, pendulum, mountain car; PPO, REINFORCE, GRPO, DQN | `ReinforcementTrainer`, `OffPolicyTrainer` / `idrak reinforce --env cartpole` | Tiny | L | needs Idrak.Reinforcement + .Plugins | not used | None. |
| RL7 | Bandit simulator | Tests choice strategies | `BanditEnvironment` / `idrak reinforce --env bandit` | Tiny | M | needs Idrak.Reinforcement + .Plugins | not used | None. |
| RL5 | Custom simulation platform | Trains agents in your own simulation | `IEnvironment`, `IEnvironmentKind`, `RolloutCollector` / API only | Tiny | L | needs Idrak.Reinforcement | not used | None. |
| RL2 | Reasoning tuner with checkable rewards | Improves a model on tasks with checkable answers | `LanguageModelPolicy`, `TextRewards` / `idrak reinforce --env prompts` | Small to Medium | L | needs Idrak.Reinforcement | not used | None in the app. |
| RL3 | Coding-agent trainer | Trains a coder to pass hidden tests | `CodingEnvironmentKind`, `CodingRewards` / `idrak reinforce --env coding` | Small to Medium | L | needs Idrak.Reinforcement + .Plugins | not used | None in the app. |
| RL4 | Judge-model reward | A second model scores answers with yes or no | `JudgeReward` / API only | Small to Medium | M | now; training with it needs Idrak.Reinforcement | not used (`Application/Study/AnswerScorer.cs:146`) | The quiz already has its own AI judge. A yes/no probability would be steadier than reading its text; `AnswerScorer` (TX7) gives that too. |
| RL6 | Tuning from user feedback | Turns accepted and rejected answers into training pairs | `PreferencePairSources`, `PreferenceInfoKeys` / `idrak reinforce --pairs group` | Small to Medium | L | needs Idrak.Reinforcement | not used | Apply and Discard clicks are the right data. Long-term idea; see TR2. |

### 3.13 Serving and APIs

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| SV1 | OpenAI-compatible local server | `/v1` chat, completions and embeddings for any client | `MapCompletionsApi`, `MapChatApi` / `idrak serve`, `idrak api` | Small to Large | M | needs Idrak.AspNetCore | not used | Low: MCP already shares Maswadda's models. It would let editors use them, at the cost of ASP.NET Core in the app. |
| SV2 | Team model gateway | Several models, API keys, logs, metrics | `MapCompletionsApi`, `EngineHosting`, `MetricsRecorder` / `idrak serve`, `idrak server keys add` | Small to Large | L | needs Idrak.AspNetCore | not used | None. |
| SV3 | Browser chat page | A web chat page over the local server | `MapCompletionsApi` / `idrak ui` | Small to Medium | S | needs Idrak.Cli | not used | None: Maswadda is the user interface. |
| SV4 | Embedding API | Text to vectors over HTTP | `CompletionsApiOptions`, `TextEncoder`, `IEmbedder` / `idrak embed` | Tiny to Small | M | needs Idrak.AspNetCore; in-process embeddings are available and used | not used | None. Embeddings already run in the app and over MCP. |
| SV5 | Own ASP.NET Core app with the engine | Models inside any web application | `MapGenerate`, `InferenceEngineBuilder` / `idrak new webapi` | Tiny to Medium | L | needs Idrak.AspNetCore | not used | None. |
| XE1 | Inference engine | Hosts named models: load on first use, keep-alive, leases, batching, queue limits | `InferenceEngine`, `EngineHosting`, `ModelHost`, `KeepAlive` / `idrak serve` | none extra | M | now | partly used (`Ai.Idrak/IdrakModelHost.cs:93`) | Loading, leases, keep-alive and idle unload are Idrak's `ModelHost`. The engine's batching and queue limits are not used. |
| SV6 | ONNX model serving | Runs ONNX models from other tools | `OnnxModule`, `OnnxImport`, `Predictor` / `idrak onnx check` | Tiny to Small | M | needs Idrak.Onnx.Runtime; Idrak's own import works now, for one input and one output | not used | A ready ONNX background remover or detector could fill the VS2 and VS3 gap, if it has one input and one output. |
| SV7 | Guaranteed JSON by schema | Limits decoding to valid JSON | not built / `idrak run --schema` (checks afterwards) | Small to Medium | M | planned; constrained decoding is not built in Idrak | not used | Would make mind maps, tags and commands reliable on tiny models. Worth asking Idrak for. |

### 3.14 Cluster and distributed

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| CL1 | Cluster planner and simulator | Predicts and simulates training on many machines | `TopologyBuilder`, `InProcessCluster` / `idrak cluster init`, `idrak cluster inspect`, `idrak cluster sim` | Tiny to Medium | L | needs Idrak.Cluster + Idrak.Network | not used | None. |
| CL4 | Fault-tolerance testbed | Simulates and replays failures | `BuiltInFailures`, `EventLog`, `ClusterReplay` / `idrak cluster replay`, `idrak cluster ui` | Tiny to Small | L | needs Idrak.Cluster | not used | None. |
| CL5 | Link benchmark | Measures speed between machines | `LinkBench`, `LinkCalibration` / `idrak cluster bench`, `idrak cluster calibrate` | None | M | needs Idrak.Network + Idrak.Cluster | not used | None. |
| CL2 | Multi-machine training | One model trained on several machines | `AllReduceSyncProvider`, `LocalhostCluster` / `idrak cluster start`, `idrak tune --cluster` | Small to Medium | L | needs Idrak.Network + Idrak.Cluster | not used | None. |
| CL3 | Pipeline-parallel pre-training | Layers spread over devices | `PipelineStage`, `PipelinePlan` / `idrak pretrain --placement pipeline` | Medium to Large | L | needs Idrak.Network | not used | None. |
| CL6 | Multi-host serving | One large model over several machines | `PipelineStage` (`Serve`) | Large | L | planned; the serving tier is not built; only generation across stages is | not used | None. |

### 3.15 Mobile and desktop apps

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| MB1 | On-device chat app | Private chat on Android | `ChatFeature`, `ModelStore` / API only | Small to Medium | L | needs Idrak.Maui | not used | Only if Maswadda gets a phone app. |
| MB2 | Offline voice notes | Record and transcribe on the phone | `TranscribeFeature` / API only | Tiny to Small | L | needs Idrak.Maui | not used | A good first piece of a Maswadda phone companion. |
| MB3 | Phone document scanner | Photograph, clean and read a page | `OcrFeature`, `VisionReaderService` / API only | Small to Medium | L | needs Idrak.Maui | not used | Same as MB2. |
| MB4 | Read-aloud app | Installed voices on the phone | `SpeakFeature` / API only | Tiny | L | needs Idrak.Maui | not used | Only with a phone app. |
| MB5 | Field recorder with live cleanup | Cleans sound while recording | `AudioProcessFeature`, `WaveformView` / API only | None to Tiny | L | needs Idrak.Maui | not used | Only with a phone app. |
| MB6 | Desktop AI workbench | Windows app with every lab and an `idrak` terminal | `TerminalFeature`, `IdrakCommands` / API only | Tiny to Medium | L | needs Idrak.Maui + Idrak.Cli.Commands | not used | None: Maswadda is WPF. `IdrakCommands.Run` alone could run `idrak` commands inside a terminal card. |
| PL5 | iPhone and Mac app | Models on Apple hardware | Idrak.CoreML (reserved, no types) | Small to Medium | L | planned; no Metal device, no iOS target, empty Idrak.CoreML | not used | None. |
| PL7 | Shared application starter kit | Common settings, model hosting and downloads for every app | Idrak.Extensions (reserved, no types) | None | M | planned; Idrak.Extensions is an empty reserved package | not used | Could one day replace Maswadda's downloader. |

### 3.16 Devices, speed and models

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| PF1 | Device health checker | Checks drivers, devices, caches and disk; proves a device against the CPU | `ComputeResources` / `idrak doctor`, `idrak check`; `idrak devices --prove` (newer branch) | None or Small | S | now; the proof (`DeviceProof`, `--prove`) is on the newer branch only | partly used (`Ai.Idrak/Extras/IdrakDeviceFitServices.cs:330`) | AI Doctor covers most of it with its own short self-test. `DeviceProof` would be a stronger test later. |
| PF4 | Model memory planner | Says if a model fits before loading | `ModelMemory`, `AutoWeights`, `WeightPlacements` / `idrak memory` | Small to Large | S | now | used (`Ai.Idrak/Core/IdrakLoadPlanner.cs:98`) | In use for "Will it run here?". |
| XD1 | CUDA, Vulkan and HIP devices | GPU support with no extra native files | `Device`, `ComputeResources` / `idrak devices` | None | S | now; `BuiltInDevices` in the docs is a newer name | used (`Ai.Idrak/IdrakDeviceResolver.cs:1`) | In use: the user picks a device per model. |
| XD2 | CPU and memory limits | Caps threads and memory while running | `ComputeResources` / environment variables | None | S | now | used (`Ai.Idrak/Extras/IdrakDeviceFitServices.cs:173`) | In use for Eco mode. |
| PF2 | Model benchmark suite | Tokens per second and memory, saved and compared | `Profiler`, `ModelMemory` / `idrak bench` | Small to Large | S | now; `idrak bench documents` is on the newer branch only | partly used (`Ai.Idrak/Arena/IdrakModelRunner.cs:19`) | The Arena measures speed and memory during its runs. |
| PF3 | Profiler | Time and memory per layer; 13 probes | `Profiler`, `JsonLinesLogger` / `idrak profile`, `idrak trace` | Small to Medium | S | now | not used | For developers who ask why a feature is slow. |
| PF6 | Telemetry exporter | Library events to logs or dashboards | `Telemetry`, `ChannelTelemetry`, `MetricsRecorder` / `idrak serve --metrics` | None | S | now; the `/metrics` route needs Idrak.AspNetCore | partly used (`Ai.Idrak/Mcp/IdrakMcpServerHost.cs:74`) | Used for MCP events only. Generation and load events could feed the hardware panel and the log. |
| PF5 | Custom kernel kit | Your own GPU code in C# | `CudaKernel`, `VulkanKernel`, `GcnKernel` / `idrak kernels`, `idrak kernels dump` | None | L | now | not used | None. |
| PF7 | Android device bring-up | Prepares a phone to run `idrak` | `IdrakCommands` / `idrak setup android`, `idrak report` | None | M | needs Idrak.Cli.Commands | not used | None. |
| IX3 | Model cache manager | Finds, downloads, checks and removes models | `HuggingFaceModels`, `Downloader`, `ModelSource` / `idrak pull`, `idrak list`, `idrak search`, `idrak alias set` | None | S | now | used (`Ai.Idrak/Core/IdrakModelDownloader.cs:90`) | In use. Hub search is not offered to the user. |
| IX2 | Model format converter | GGUF to Hugging Face, merges adapters, re-encodes weights | `GgufModel`, `PretrainedOptions`, `PretrainedModel` (`SaveHuggingFace`) / `idrak convert`, `idrak merge` | Small to Large | S | now | partly used (`Ai.Idrak/IdrakModelHost.cs:122`) | GGUF loading and automatic weight formats are used. Converting files on disk is not needed. |
| IX1 | ONNX converter | Moves models to and from ONNX | `OnnxExport`, `OnnxImport` / `idrak onnx import`, `idrak onnx export`, `idrak onnx check` | Tiny to Small | M | now; comparing with ONNX Runtime needs Idrak.Onnx.Runtime | not used | A route to small vision models. Export: none. |
| IX4 | Deployment packager | One `.ikm` file per model | `ModelPackage` / `idrak package` | Tiny to Small | S | now | not used | Only if Maswadda ships its own small trained model. |
| IX5 | Checkpoint diff | Compares two checkpoints | `SafeTensorsReader`, `GgufFile` / `idrak diff` | Small to Medium | S | now | not used | None. |

### 3.17 Extending Idrak

| ID | Feature | What it does | Idrak library / command | Model | Size | Availability | Maswadda today | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| EX1 | New model family | Adds a model architecture | `PretrainedArchitecture`, `DecoderSpec`, `IIdrakPlugin` / `idrak new plugin` | Small to Large | L | now; the `IFamilyProvider` hand-over is newer; now families are registered | not used | Only if a wanted model is not supported (for example Phi or DeepSeek-V3). |
| EX3 | Audio or image step plug-in | Adds a named processing step | `IAudioProcessor`, `ILiveAudioProcessor`, `IImageTransform` / `idrak audio processors` | None | S | now | not used (`Ai.Idrak/PerspectiveRectifier.cs:8`) | Maswadda's perspective fix could become a named step and be used in image pipelines. |
| EX5 | Data source or format plug-in | Adds a place or format to read data from | `IDatasetSource`, `IDataFileFormat` / API only | None | S | now | not used | None. |
| EX4 | New device backend | Adds another accelerator | `Backend` / `idrak kernels` | None | L | now; `IDeviceKind` and `DeviceProof` are newer | not used | None. |
| EX2 | Conformance suite | Tests your own implementation of a contract | `Conformance`, `Stress`, `Regression` / API only | None | S | needs Idrak.Abstraction.Testing | not used | Small: could test Maswadda's own tool registry only if a matching suite exists (not checked). |

## 4. Best next features for Maswadda

Ranked by benefit for the effort. Sizes are estimates.

| # | Feature | Size | Availability | Why |
|---|---|---|---|---|
| 1 | Search long cards fully: text chunking (XR1) | S | now | Done. "Ask my pads" can build on it. |
| 2 | Ask my pads, with source cards (RS1) | M | now | The index and the chat model are already there; `Rag` joins them and returns the cited cards. |
| 3 | Pick tags by scoring, not by JSON (TX7) | S | now | Tried and left out: the small models tagged fewer cards correctly. See TX7. |
| 4 | Keep search vectors between runs (XR2) | S | now | Done. |
| 5 | Streaming answers (TX1) | M | now | Done for summarize, translate, rewrite and thread replies. The web research summary still waits for the whole answer. |
| 6 | Voices in the download list (AU3) | S | now | Done: the Arabic and English MMS voices, for non-commercial use. Streaming speech (XS2) is done for the quiz. |
| 7 | Give the local model tools (AG1, AG3, XA1) | M | now | Maswadda has the tools, the MCP servers and the registry. Only the link to the conversation is missing. For board commands, Qwen3-0.6B and 1.7B were tested and did worse than with JSON, so this needs a stronger model. |
| 8 | Optional vision model for hard images (VS5, XV1) | M | now | Reads handwriting and tables, and makes image cards searchable by description. Needs a 1B to 8B model, so offer it above the Tiny tier. |
| 9 | Words while you speak (AU2) | M | now | Done: dictation, voice commands and live cards run on Idrak's `LiveTranscriber`. |
| 10 | Real PDF reading and page images (DC1, DC7) | S | newer branch | Brings back text from PDF cards, reads scanned and encrypted PDFs and gives thumbnails. Do it when Maswadda moves to newer Idrak packages. |

## 5. Often missed

Things Idrak has that Maswadda writes itself, works around, or leaves unused.

| Idrak has | What Maswadda does | Evidence | Usable now? |
|---|---|---|---|
| `Rag` with citations | Answers web research with it, but not questions about the cards | `Ai.Idrak/IdrakCitedAnswerService.cs:47` | Yes |
| `AnswerScorer` for fixed choices | Asks for JSON, repairs it, then falls back to keywords | `Ai.Idrak/IdrakCardClassifierService.cs:57` | Yes, but it tagged worse on the small models (TX7) |
| `Conversation.Tools` | Builds a tool registry, but never passes it to the local model | `Ai.Idrak/IdrakMcpToolHubService.cs:97`; `Ai.Idrak/IdrakSpatialConversationService.cs:114` | Yes |
| Streaming generation | Shows summaries, translations, rewrites and thread replies while they are written. The web research summary and the scratchpad-to-code result still wait for the full reply | `Ai.Idrak/IdrakCitedAnswerService.cs:68`; `Ai.Idrak/IdrakScratchpadToCodePipeline.cs:141` | Yes |
| `ISpeechSynthesizer.SpeakStream` | The narrated tour makes each card's whole clip first and plays it with `MediaPlayer` | `App/Voice/SpeechPlaybackService.cs:218` | No: `AudioPlaybacks` has no pause and resume |
| Whisper beam search and speech translation | Always uses one beam, and only the "transcribe" task | `Ai.Idrak/IdrakAudioTranscriptionService.cs:68` | Yes, but whisper-tiny and whisper-base translate Arabic wrongly |
| Vision-language models | Refuses them everywhere, by design | `Ai.Idrak/Core/ModelClassifier.cs:99` | Yes, needs a policy decision |
| T5 and mT5 models | Refuses them, by design | `Ai.Idrak/Core/ModelClassifier.cs:124` | Yes, needs a quality test |
| `RetrievalTools.Search` | Not referenced in Maswadda | No use found in `src` | Yes |
| Speculative decoding | Not referenced in Maswadda | No use found in `src` | Yes |
| PDF reader | Reads no PDF text; its own reader was removed on 24 December 2026 | No PDF reading code is left in `src` | No, newer branch |
| PDF page drawing | Does not draw or OCR PDF pages; the preview shows the file in WebView2 | `App/Controls/QuickPreviewDrawer.xaml:540` | No, newer branch |

Two of these are deliberate choices, not mistakes: no vision-language models and no T5 models.

## 6. The move to newer Idrak packages (24 December 2026)

- **Nothing is registered any more.** Maswadda hands Idrak's families to each load (`Ai.Idrak/Core/IdrakFamilies.cs`) and its device kinds to each device list (`Ai.Idrak/Core/IdrakDevices.cs`).
- **The default device is the app's to set.** Maswadda sets it to Idrak's own measured pick, `DeviceProof.Fastest`.
- **Weights stay as the file stores them.** The old packages chose a smaller format (int8, int4) by themselves when a model did not fit. The new ones keep the stored type and split the layers between the device and system memory. `PretrainedOptions.Weights` writes them as a smaller type when the app asks; Maswadda does not ask yet.
- **The first run of each model is slow on a new computer.** Idrak measures the GPU once and saves the result.
- **What it brings:** all PDF features, font writing, WOFF fonts and the stronger device check.

## 7. Not confirmed

- No model was run, except where a row gives a test. Statements about quality, such as tool calling on tiny models or T5 against chat for translation, are ideas to test.
- No Arabic-capable reranker model was looked for or tested (RS4).
- The source gives no memory figures, so none are listed.
- The user interface was not opened.
- Benefits and sizes are judgements from reading both code bases.
