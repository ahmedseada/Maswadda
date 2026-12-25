# Idrak features from the command-line reference, and what Maswadda would gain

This document lists the AI features that Idrak shows in its command-line reference, `docs/cli.md`. For each one it says how much work it is to add to Maswadda, whether Maswadda can use it now, and what Maswadda would gain.

People keep missing features that Idrak already has. Look here before you write new AI code.

## Sources

| Source | Version |
|---|---|
| Idrak `docs/cli.md`, branch `origin/app-catalog` | commit `12cba2013c36170e952dc16e2a8820f38c772501`, 2026-12-24 |
| Idrak packages that Maswadda uses | built from commit `fc540d7c46de490117b9b7d8cd3f5b9efe9ca7d1` (`migration`), 2026-12-25 |
| Maswadda source | commit `b8c28b33d00c94f5c7a8e24426136e4afbb697c8` (`main`), 2026-12-24 |

Each feature was checked in the Idrak source at the version Maswadda used until 24 December 2026, `5d718ed6`. Check it again at `fc540d7c` before you use it: names have changed, and more is available.

This was a reading task. Nothing was built or run, and no model was downloaded. "Available now" means that the code is in the packages. It does not mean that it was tested in Maswadda.

A few rows are not commands. They are library features or gaps that `cli.md` or the source shows next to a command. The command column says so.

## Legend

**Work** (an estimate of the effort to add it to Maswadda, not the size of a model)

| Mark | Meaning |
|---|---|
| S | Small: about one call to Idrak and a small screen change |
| M | Medium: a new service and a screen |
| L | Large: a new subsystem or workflow |

**Availability**

| Mark | Meaning |
|---|---|
| available now | In the Idrak packages that Maswadda already references |
| needs *package* | In another Idrak package. `Idrak.Cli` is the command-line tool, not a library: the feature must be called as a program or rebuilt |
| newer branch only | On `origin/app-catalog`, not in Maswadda's version |
| planned or unverified | Not built yet, or stated as a gap |

**Maswadda**: *used*, *partly used* (some of it, or Maswadda does part of the job itself), *not used* (Maswadda does not call it; the last column says when Maswadda has its own code).

## Totals

170 features: 125 available now, 36 need another package, 5 on the newer branch only, 4 planned or unverified. Maswadda uses 36, partly uses 28 and does not use 106. Work: 109 S, 32 M, 29 L.

| Category | Features | Used | Partly used | Not used |
|---|---|---|---|---|
| Text and LLM chat, generation | 20 | 5 | 5 | 10 |
| Embeddings, search and retrieval | 10 | 4 | 2 | 4 |
| Code | 8 | 2 | 2 | 4 |
| Vision | 8 | 0 | 4 | 4 |
| OCR and documents | 7 | 1 | 0 | 6 |
| Image generation | 2 | 1 | 0 | 1 |
| Audio and speech | 25 | 11 | 6 | 8 |
| Video | 1 | 0 | 0 | 1 |
| Training and fine-tuning | 27 | 0 | 0 | 27 |
| Data preparation and synthetic data | 12 | 2 | 0 | 10 |
| Models, quantisation and formats | 16 | 4 | 2 | 10 |
| Serving, agents and MCP | 11 | 3 | 2 | 6 |
| Devices and performance | 15 | 2 | 4 | 9 |
| Evaluation and design | 8 | 1 | 1 | 6 |

## Best next features for Maswadda

Ranked by benefit for the work. All ten are available now.

| # | Feature | Work | Why |
|---|---|---|---|
| 1 | Better transcription of hard recordings (partly done) | S | The no-speech check is on since 24 December 2026, so silence is left out. The temperature fallback and a names hint were tested and left out: see their rows below. |
| 2 | Show answers as they are written (done for card text and threads) | S | Summarize, translate, rewrite and thread replies show their text while it is written. The web research summary still waits for the whole answer. |
| 3 | Ask your notes, with citations | M | The search index and the chat model are already there, and web research already answers with `Rag.For`. Over the cards it would give links back to them. |
| 4 | Transcribe Arabic speech to English | S | Tested on 24 December 2026 and left out: whisper-tiny and whisper-base invent the English. Test it again with whisper-small. |
| 5 | Stop repeated text early (done) | S | `RepeatStop` ends a stuck reply at once, in every shared chat action. |
| 6 | Find the right passage in long cards | S | Done: Idrak's chunker splits every card, so text at the end of a long card is found. |
| 7 | Clean the sound before transcribing files | S | Tested on 24 December 2026 and left out: the cleaned sound gave more wrong words. |
| 8 | Start read-aloud sooner (done for the quiz) | S | `SpeakStream` gives the sound piece by piece. The narrated tour still waits for each card's whole recording: it needs pause, which Idrak's playback does not have. |
| 9 | Let the model use tools | M | A chat could call MCP servers by real tool calls. For board commands this was tested with Qwen3-0.6B and 1.7B and was worse than repaired JSON, so it needs a stronger model. |
| 10 | Live transcription | M | Done: dictation, voice commands and live cards run on Idrak's `LiveTranscriber`. |

Next in line: batched tagging of many cards (M). A shared prompt cache and tagging by scoring a fixed list were tried on 24 December 2026 and left out: see their rows below.

After an Idrak package update: read and draw PDFs. Maswadda reads no PDF text today: its own reader was removed on 24 December 2026, because Idrak has one.

A decision for the owner: vision-language models. Maswadda excludes them on purpose (`Maswadda.Ai.Idrak/Core/ModelClassifier.cs:99`). They would bring image questions, handwriting and tables, but `cli.md` starts at Gemma 3 4B, which is heavy for small laptops.

## Often missed

Things that Idrak already does, and that Maswadda rebuilds, works around or leaves unused. Paths are under `src/`.

| What Idrak has | What Maswadda does | Evidence |
|---|---|---|
| `TranscriptionOptions.TemperatureFallback`, off by default | Off on purpose: on noisy Arabic it gave more wrong words, and it cannot be combined with the log-probability threshold that the no-speech check needs here | `Maswadda.Ai.Idrak/IdrakAudioTranscriptionService.cs:71` |
| `TextGenerator.KeepCache` and `SharePrefix` reuse the start of a prompt | Off on purpose for one-off calls: a kept cache would hold about 121 MB while idle (Qwen3-0.6B, 2,048 tokens). Maswadda's system prompts are short (19 to 53 tokens measured), so `SharePrefix`, which shares whole pages of 64 tokens, reused nothing | `Maswadda.Ai.Idrak/Core/IdrakChat.cs:44`, `Maswadda.Ai.Idrak/Core/IdrakFim.cs:46` |
| `ChatGenerator.StreamAsync` | Shows card text actions and thread replies while they are written. The web research summary and the scratchpad-to-code result still wait for the full answer | `Maswadda.Ai.Idrak/Core/IdrakChat.cs:66`, `Maswadda.Ai.Idrak/IdrakCitedAnswerService.cs:68` |
| `Rag.For(...)` with citations | Answers web research with it, but has no question-answering over cards | `Maswadda.Ai.Idrak/IdrakCitedAnswerService.cs:47` |
| `AudioPlaybacks` (Windows playback) and `SpeakStream` | The quiz uses both. The narrated tour writes a WAV file, then plays it with `MediaPlayer`, because `IAudioOutput` has no pause and resume | `Maswadda.App/Voice/SpeechPlaybackService.cs:218` |
| `ConversationBuilder.Tool` and MCP tools in a chat | Asks for JSON text and parses it into board commands. Kept after a test on 24 December 2026: over 17 requests, each with 2 and with 30 pads, tool calling got 3 of 34 right against 3 with Qwen3-0.6B, and 6 against 13 with Qwen3-1.7B. The tool schemas take about 1,800 of the Tiny tier's 2,048 tokens. Rerun `LiveBoardCommandPlannerTests` when the models change | `Maswadda.Application/Ai/Commands/BoardCommandPlanner.cs:66` |
| `CodingTools` file tools (read, edit, write) | Uses the command runner and `list_files`. The code checker keeps its own reader: Idrak's has no size limit, no binary check, and no check for alternate data streams. The staged writer keeps its own writer: Idrak's does not write through a temporary file or keep LF line endings | `Maswadda.Infrastructure/CodeCheck/LinkedFolderFileReader.cs:12`, `Maswadda.Application/StagedWriting/StagedWritingSession.cs:972` |
| PDF text and page drawing with `PdfDocument` and `CoverageDocumentDrawer` (newer branch only) | Reads no PDF text. Its own reader was removed on 24 December 2026; PDF cards still open and preview | No PDF reading code is left in `src` |

Not rebuilt for lack of knowledge: the perspective correction (`Maswadda.Ai.Idrak/PerspectiveRectifier.cs:13`) and the transparent PNG writer (`Maswadda.Ai.Idrak/TransparentPngCodec.cs:10`). Idrak's warp is internal, on the newer branch too, and its image type has no transparency in Maswadda's version. Clustering of cards (`Maswadda.Application/CanvasIntelligence/VectorClustering.cs:11`) has no Idrak equivalent that I found, and neither have the pairwise similarity and centroids behind it, the duplicate finder and auto-file (`Maswadda.Application/CanvasIntelligence/SimilarityMath.cs:12`).

## Feature tree

Each line shows: work, availability, Maswadda status.

```text
Idrak (docs/cli.md)
├── Text and LLM chat, generation
│   ├── Chat and answers
│   │   ├── Interactive chat  [S | available now | partly used]
│   │   ├── One-shot answer  [S | available now | used]
│   │   ├── Batched prompts  [M | available now | not used]
│   │   ├── Compare two models  [S | needs Idrak.Cli | not used]
│   │   ├── Raw completion  [S | available now | used]
│   │   └── Encoder-decoder models with beam search  [M | available now | not used]
│   ├── Answer control
│   │   ├── Sampling settings  [S | available now | partly used]
│   │   ├── Model's recommended sampling  [S | available now | not used]
│   │   ├── Loop stop  [S | available now | used]
│   │   ├── Thinking on or off  [S | available now | used]
│   │   ├── JSON answers against a schema  [S | available now | partly used]
│   │   ├── Forced JSON schema while generating  [L | planned or unverified | not used]
│   │   ├── Prompt cache for one conversation  [S | available now | partly used]
│   │   ├── Prompt cache shared between generations  [M | available now | not used]
│   │   └── Speculative decoding  [M | available now | not used]
│   └── Prompts, tokens and templates
│       ├── Token count and offsets  [S | available now | used]
│       ├── Chat template view  [S | available now | partly used]
│       ├── Tokenizer options  [S | available now | not used]
│       ├── Adapter at chat time  [M | available now | not used]
│       └── Sound in chat  [L | available now | not used]
├── Embeddings, search and retrieval
│   ├── Embeddings
│   │   ├── Text embeddings  [S | available now | used]
│   │   └── Embeddings from decoder models  [M | planned or unverified | not used]
│   ├── Search
│   │   ├── Index a folder  [M | available now | partly used]
│   │   ├── Chunking  [S | available now | used]
│   │   ├── Keyword search (BM25)  [S | available now | used]
│   │   ├── Hybrid search  [S | available now | used]
│   │   └── Re-ranking  [M | available now | not used]
│   └── Answers from your notes
│       ├── Ask your notes, with citations  [M | available now | partly used]
│       ├── Search as a chat tool  [M | available now | not used]
│       └── Retrieval quality  [S | needs Idrak.Cli | not used]
├── Code
│   ├── Writing and checking code
│   │   ├── Fill-in-the-middle completion  [S | available now | used]
│   │   ├── Coding agent  [L | available now | not used]
│   │   ├── Coding tools  [M | available now | partly used]
│   │   ├── Command sandbox  [S | available now | used]
│   │   ├── Container sandbox  [M | needs Idrak.Reinforcement.Plugins | not used]
│   │   ├── Coding languages  [S | available now | partly used]
│   │   └── Write approvals  [S | available now | not used]
│   └── Code data
│       └── Code repository to training data  [L | available now | not used]
├── Vision
│   ├── Image understanding
│   │   ├── Chat about an image  [L | available now | not used]
│   │   ├── Image options per model  [S | available now | not used]
│   │   ├── Image clean-up before reading  [S | available now | partly used]
│   │   └── Image embeddings and features  [M | available now | not used]
│   └── Image models
│       ├── Classify images  [M | available now | partly used]
│       ├── Detect objects  [M | available now | partly used]
│       ├── Segment images  [M | available now | partly used]
│       └── Check a vision model  [S | needs Idrak.Cli | not used]
├── OCR and documents
│   ├── Reading text in images
│   │   ├── Read text lines  [S | available now | used]
│   │   ├── Page OCR with a vision-language model  [L | available now | not used]
│   │   └── Train a line reader  [L | available now | not used]
│   └── PDF and documents
│       ├── Read and draw PDFs  [M | newer branch only | not used]
│       ├── Write, edit, fill and sign PDFs  [L | newer branch only | not used]
│       ├── Redact a PDF  [M | newer branch only | not used]
│       └── PDF text layout  [S | newer branch only | not used]
├── Image generation
│   └── Images from text
│       ├── Image generation  [L | planned or unverified | not used]
│       └── Draw text as an image  [S | available now | used]
├── Audio and speech
│   ├── Speech to text
│   │   ├── Transcribe a recording  [S | available now | used]
│   │   ├── Subtitles  [S | available now | used]
│   │   ├── Translate speech to English  [S | available now | not used]
│   │   ├── Fallback for hard recordings  [S | available now | partly used]
│   │   ├── Names and spelling hint  [S | available now | partly used]
│   │   ├── Beam search and long recordings  [S | available now | partly used]
│   │   ├── Live transcription  [M | available now | used]
│   │   ├── Microphone capture  [S | available now | used]
│   │   └── Clean before transcribing  [S | available now | not used]
│   ├── Text to speech
│   │   ├── Read text aloud  [S | available now | used]
│   │   ├── Speak long text in pieces  [S | available now | partly used]
│   │   ├── Voice settings  [S | available now | partly used]
│   │   └── Phonemizer  [S | available now | partly used]
│   ├── Personal voices
│   │   ├── Add a voice from clips  [L | available now | not used]
│   │   ├── Speak in an installed voice  [M | available now | not used]
│   │   ├── Manage voices  [S | available now | not used]
│   │   ├── Share voices  [S | available now | not used]
│   │   └── Train a voice  [L | available now | not used]
│   ├── Sound cleaning
│   │   ├── Audio pipeline  [S | available now | used]
│   │   ├── List of processors  [S | available now | not used]
│   │   ├── RNNoise  [S | available now | used]
│   │   └── MP3 and WAV writing  [S | available now | used]
│   └── Sound data tools
│       ├── Convert and split recordings  [S | available now | used]
│       ├── Align words to sound  [M | available now | used]
│       └── Log-mel features  [S | available now | used]
├── Video
│   └── Video
│       └── Video understanding or generation  [L | planned or unverified | not used]
├── Training and fine-tuning
│   ├── Fine-tuning a chat model
│   │   ├── Tune with adapters  [L | available now | not used]
│   │   ├── Learn from preferences  [L | available now | not used]
│   │   ├── Tune on images  [L | available now | not used]
│   │   ├── Tune on sound  [L | available now | not used]
│   │   ├── Classify by scoring choices  [M | available now | not used]
│   │   └── Tuning settings file  [S | needs Idrak.Cli | not used]
│   ├── Other ways to train
│   │   ├── Reinforcement learning of a chat model  [L | needs Idrak.Reinforcement | not used]
│   │   ├── Reinforcement learning on numeric tasks  [L | needs Idrak.Reinforcement | not used]
│   │   ├── Distil a big model into a small one  [L | available now | not used]
│   │   ├── Train a small network  [L | available now | not used]
│   │   ├── Image training extras  [M | available now | not used]
│   │   ├── Resume a run  [S | available now | not used]
│   │   ├── Training history  [S | needs Idrak.Cli | not used]
│   │   ├── Use a trained model  [M | available now | not used]
│   │   └── Package a model  [S | available now | not used]
│   ├── New models from scratch
│   │   ├── Create a model  [L | available now | not used]
│   │   ├── Model spec file  [S | needs Idrak.Cli | not used]
│   │   ├── Pretrain a model  [L | available now | not used]
│   │   ├── Train speech models  [L | available now | not used]
│   │   ├── Pretraining settings file  [S | needs Idrak.Cli | not used]
│   │   └── Demo training  [S | needs Idrak.Cli | not used]
│   └── Several machines
│       ├── Cluster setup  [L | needs Idrak.Cluster | not used]
│       ├── Cluster simulation  [L | needs Idrak.Cluster | not used]
│       ├── Cluster runs  [L | needs Idrak.Cluster | not used]
│       ├── Link speed  [L | needs Idrak.Network, Idrak.Cluster | not used]
│       ├── Transports  [S | available now | not used]
│       └── Cluster dashboard  [L | needs Idrak.Cli | not used]
├── Data preparation and synthetic data
│   ├── Datasets
│   │   ├── Get datasets  [M | available now | not used]
│   │   ├── Look at and check data  [S | available now | not used]
│   │   ├── Data statistics  [S | available now | not used]
│   │   ├── Convert data  [S | available now | not used]
│   │   ├── Remove duplicates  [S | available now | not used]
│   │   └── Split, sample and mix  [S | available now | not used]
│   ├── Made-up data
│   │   ├── Random text  [S | available now | used]
│   │   ├── Font check  [S | available now | used]
│   │   ├── Font maps for old fonts  [S | available now | not used]
│   │   └── Scan-looking pages  [M | available now | not used]
│   └── Preparing text for training
│       ├── Train a tokenizer  [M | available now | not used]
│       └── Token files  [S | available now | not used]
├── Models, quantisation and formats
│   ├── Getting models
│   │   ├── Download a model  [S | available now | used]
│   │   ├── Search the hub  [M | needs Idrak.Cli | not used]
│   │   ├── Hub tokens  [S | needs Idrak.Cli | not used]
│   │   ├── List and remove cached models  [S | needs Idrak.Cli | partly used]
│   │   └── Short names  [S | needs Idrak.Cli | not used]
│   ├── Knowing a model
│   │   ├── Model facts  [S | available now | partly used]
│   │   ├── Memory plan  [S | available now | used]
│   │   ├── Inspect a file  [S | available now | not used]
│   │   ├── Verify a download  [S | needs Idrak.Cli | not used]
│   │   └── Compare two checkpoints  [S | needs Idrak.Cli | not used]
│   └── Changing a model
│       ├── Merge an adapter  [S | available now | not used]
│       ├── Convert GGUF to a folder  [S | available now | not used]
│       ├── Smaller weights  [S | available now | used]
│       ├── Smaller cache  [S | available now | used]
│       ├── ONNX import and export  [M | available now | not used]
│       └── ONNX check  [S | needs Idrak.Onnx.Runtime | not used]
├── Serving, agents and MCP
│   ├── Serving models
│   │   ├── Local model server  [L | needs Idrak.AspNetCore | not used]
│   │   ├── Web chat page  [M | needs Idrak.Cli | not used]
│   │   ├── Manage a running server  [S | needs Idrak.Cli | not used]
│   │   ├── API keys  [S | needs Idrak.Cli | not used]
│   │   ├── Call and check a server  [S | needs Idrak.Cli | not used]
│   │   └── Keep models loaded, then unload  [S | available now | used]
│   └── Tools for models
│       ├── Tools in a chat  [M | available now | not used]
│       ├── MCP tools in a chat  [M | available now | partly used]
│       ├── List and test tools  [S | available now | partly used]
│       ├── Web page tool  [S | available now | used]
│       └── MCP server  [S | available now | used]
├── Devices and performance
│   ├── Devices
│   │   ├── Device list  [S | available now | used]
│   │   ├── Device proof  [S | newer branch only | not used]
│   │   ├── Health check  [S | needs Idrak.Cli | partly used]
│   │   ├── Machine report  [S | needs Idrak.Cli | not used]
│   │   └── Android setup  [S | needs Idrak.Cli | not used]
│   ├── Fitting bigger models
│   │   ├── Split a model between GPU and CPU  [S | available now | used]
│   │   ├── Mixture-of-experts placement  [S | available now | not used]
│   │   ├── Load layers on first use  [S | available now | not used]
│   │   ├── Long prompts in pieces  [S | available now | not used]
│   │   └── Memory and thread limits  [S | available now | partly used]
│   └── Speed tuning and diagnosis
│       ├── Kernel tuning  [S | available now | not used]
│       ├── Kernel list  [S | available now | not used]
│       ├── Live telemetry  [S | available now | partly used]
│       ├── Cache sizes and clean-up  [S | available now | partly used]
│       └── Settings and variables  [S | needs Idrak.Cli | not used]
└── Evaluation and design
    ├── Measuring
    │   ├── Speed of a model  [S | available now | partly used]
    │   ├── Answer quality  [S | available now | used]
    │   ├── Perplexity  [S | available now | not used]
    │   ├── Where the time goes  [S | available now | not used]
    │   └── Check against a reference  [S | needs Idrak.Cli | not used]
    └── Designing networks
        ├── Suggest a network  [S | needs Idrak.Cli | not used]
        ├── Explain and draw a network  [S | needs Idrak.Cli | not used]
        └── Project templates  [S | needs Idrak.Cli | not used]
```

## Details by category

The "Command" column gives the `idrak` command. The "Library" column gives the C# type to call; the types were found in the Idrak source. "Model and memory" holds what `cli.md` says. It gives almost no model sizes, so some sizes come from Maswadda's own model list (`Maswadda.Ai.Idrak/Core/RecommendedModels.cs`), and the cell says so. File references are under `src/`.

### Text and LLM chat, generation

#### Chat and answers

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Interactive chat | Streams a chat with a model; saves and loads the history; adds files with /file | `chat` | `ChatGenerator.StreamAsync`, `Conversation.StreamAsync` | Not documented. Example models: Qwen3-0.6B, 1.7B, 8B | S | available now | partly used (`Maswadda.Ai.Idrak/Core/IdrakChat.cs:61`) | Summarize, translate, rewrite and branch replies show the answer while it is written. Not used: a saved chat history and files in a message |
| One-shot answer | One answer to a prompt, then exit; can print JSON | `run` | `ChatGenerator.ChatAsync` | As chat | S | available now | used (`Maswadda.Ai.Idrak/Core/IdrakChat.cs:66`, through `StreamAsync`) | Already the base of summarize, rewrite, translate, titles and tags |
| Batched prompts | Answers many prompts together, resumable (batch of 8) | `batch` | `ChatGenerator.ChatBatch`, `ChatGenerator.StreamBatchAsync` | As chat; the cache grows with the batch | M | available now | not used | Tag, title or summarize many cards in one go. Faster than one card after another |
| Compare two models | Same prompt on two models or settings, side by side, with speed | `compare` | none in the library | Two models | S | needs Idrak.Cli | not used | None new: the model arena already compares models with its own code (Maswadda.Application/Arena/ModelArenaService.cs) |
| Raw completion | Continues a text without a chat template; stop strings | `complete` | `TextGenerator.StreamAsync` | As chat | S | available now | used (`Maswadda.Ai.Idrak/Core/IdrakChat.cs:77`) | Already used for models without a chat template. "Continue writing" was tried on 24 December 2026 and left out: with Qwen3-0.6B, 4 of 5 English notes and 1 of 5 Arabic notes got a usable sentence |
| Encoder-decoder models with beam search | T5-style models; --beams and --length-penalty | `run` | `PretrainedSeq2SeqModel.Load`, `Seq2SeqGenerator.GenerateBeams` | Example: t5-small. Size not documented | M | available now | not used | A small dedicated translator or summarizer, if a good Arabic model is found. Maswadda recognises these models but marks them unusable |

#### Answer control

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Sampling settings | Temperature, top-k, top-p, min-p, seed, repeat, presence and frequency penalties | `chat`, `run`, `batch`, `compare`, `complete`, `agent` | `GenerationOptions.MinP`, `GenerationOptions.Seed`, `GenerationOptions.PresencePenalty` | None | S | available now | partly used (`Maswadda.Ai.Idrak/Core/IdrakChat.cs:45`) | Maswadda sets temperature, top-k, top-p and repeat penalty. A seed would give repeatable arena runs |
| Model's recommended sampling | The sampling settings that the checkpoint itself recommends | `chat`, `run` | `TextGenerator.RecommendedSampling`, `PretrainedModel.RecommendedSampling` | None | S | available now | not used | Better defaults per model instead of fixed numbers. The command line's own defaults are separate |
| Loop stop | Stops when the model repeats the same tokens (--repeat-stop) | `chat`, `run`, `batch`, `agent`, `eval` | `GenerationOptions.RepeatStop` | None | S | available now | used (`Maswadda.Ai.Idrak/Core/IdrakAiServiceBase.cs:202`) | Ends a stuck reply after 4 repeats. Idrak keeps the repeated text, so text actions then generate once more. Not set for the Model Arena, the code checker or code completion |
| Thinking on or off | Shows, hides or disables reasoning text | `chat`, `run`, `agent` | `ChatRequest.Think`, `ConversationBuilder.Think` | None | S | available now | used (`Maswadda.Ai.Idrak/IdrakSpatialConversationService.cs:117`) | Already used in branch replies |
| JSON answers against a schema | Adds the schema to the prompt and checks the answer. It does not force the format | `run --schema` | `JsonRepairs.Parse` | None | S | available now | partly used (`Maswadda.Ai.Idrak/IdrakTextAssistant.cs:69`) | Maswadda already repairs JSON. The schema check itself is command-line code |
| Forced JSON schema while generating | Sampling limited to valid JSON | a stated gap | none in the library | None | L | planned or unverified | not used | Would make mind maps, tags and board commands reliable. cli.md says Idrak does not have it |
| Prompt cache for one conversation | Reuses the unchanged start of the previous prompt | `chat` | `TextGenerator.KeepCache` | Cache memory stays held | S | available now | partly used (`Maswadda.Ai.Idrak/IdrakSpatialConversationService.cs:97`) | Used by branch replies and code completion. One-off calls turn it off on purpose (Core/IdrakChat.cs:44, Core/IdrakFim.cs:46) |
| Prompt cache shared between generations | Several prompts share the pages of the same start (IDRAK_KV_SHARE_PREFIX) | env variables, `chat`, `run`, `serve` | `TextGenerator.SharePrefix`, `KeyValuePages.Publish` | Pages of 64 tokens | M | available now | not used | Tried with a real summary prompt: 0 tokens reused, because each action's system text is shorter than one page. It could help if prompts get a long common start |
| Speculative decoding | A small draft model proposes tokens, the big one checks them | `bench --draft` | `GenerationOptions.Draft`, `SpeculativeDecoding.Refusal` | Two models, same vocabulary | M | available now | not used | Faster Qwen3-8B with Qwen3-0.6B as the draft, at the Large tier. Not measured here |

#### Prompts, tokens and templates

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Token count and offsets | Tokens, ids, positions, truncation, chat-aware count | `tokenize` | `PretrainedTokenizers.TryLoad`, `ITokenizer` | Tokenizer only | S | available now | used (`Maswadda.Ai.Idrak/IdrakTokenCounterService.cs:84`) | Already used for the token budget. It does not count GGUF models exactly |
| Chat template view | Shows a model's template, tool format and a sample | `template` | `JinjaChatTemplate.Load`, `ChatTemplate` | None | S | available now | partly used (`Maswadda.Ai.Idrak/Core/IdrakChat.cs:59`) | Templates are used when chatting. Showing them would only help diagnostics |
| Tokenizer options | Settings that change how text is split | env variables | `PretrainedOptions.Tokenizer` | None | S | available now | not used | None expected for normal notes |
| Adapter at chat time | Loads a LoRA or DoRA adapter on top of a model | `chat --adapter` | `PretrainedModel.LoadAdapter`, `PretrainedOptions.MergeAdapter` | Adapter only, small | M | available now | not used | Needed before any tuned "my writing style" model can be used |
| Sound in chat | Asks a model about a recording | `chat --audio` | `ChatAudio.FromFile` | Needs an IdrakAudio audio-language model; no ready one is named | L | available now | not used | Ask questions about a voice note. No ready model was confirmed |

### Embeddings, search and retrieval

#### Embeddings

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Text embeddings | Lines or files to vectors, mean pooling, unit length, batch 32 | `embed` | `TextEncoder.Encode`, `PretrainedEncoderModel.Load` | Doc example: bert-base-uncased. Maswadda's MiniLM is about 480 MB to download (Maswadda's list) | S | available now | used (`Maswadda.Ai.Idrak/Core/LeasingEmbedder.cs:27`) | Already behind search by meaning, duplicates and flashcards |
| Embeddings from decoder models | Last-token pooling for embedders such as decoder-based ones | a stated gap | `ISequencePooler` | Not documented | M | planned or unverified | not used | Would allow newer embedding models. cli.md says there is no pooling head for them; a custom pooler can be registered |

#### Search

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Index a folder | Chunks .md, .markdown, .txt, .text and .rst files and builds an index | `rag index` | `Chunker`, `RetrievalIndex.Create` | BM25 needs no model | M | available now | partly used (`Maswadda.Ai.Idrak/Search/HybridSearchIndex.cs:227`) | Cards are indexed in passages and the index is kept on disk (`Maswadda.Ai.Idrak/Search/SearchIndexFile.cs:53`). A folder of notes or documents is not indexed |
| Chunking | 200 words with 40 overlap, or 5 sentences with 1 | `rag index --chunk` | `Chunker`, `ChunkUnit` | None | S | available now | used (`Maswadda.Ai.Idrak/Search/HybridSearchIndex.cs:199`) | Long cards are found by the right passage: 60 words with 12 overlap, to fit the 256 tokens the embedder reads |
| Keyword search (BM25) | Classic keyword ranking | `rag index`, `rag search` | `Bm25Index`, `KeywordIndexes` | None | S | available now | used (`Maswadda.Ai.Idrak/Search/HybridSearchIndex.cs:227`, `Maswadda.Ai.Idrak/Search/IdrakKeywordSearch.cs:12`) | Already used for card search and to find the code a test writer should read |
| Hybrid search | Fuses keywords and vectors by rank | `rag index --model`, `rag search` | `RetrievalIndexBuilder.Fusion` | An embedding model | S | available now | used (`Maswadda.Ai.Idrak/Search/HybridSearchIndex.cs:238`) | Already used |
| Re-ranking | A second model reads question and passage together and sorts again | library only; not a cli.md command | `CrossEncoder.Rerank`, `RagBuilder.Rerank` | A BERT cross-encoder; size not documented | M | available now | not used | Better top results in Quick Open and answers. A ready multilingual model was not confirmed |

#### Answers from your notes

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Ask your notes, with citations | Answers from the best passages and cites them as [n] | `rag ask` | `Rag.For`, `RagPipeline.StreamAsync`, `RagPipeline.CitedIn` | A chat model | M | available now | partly used (`Maswadda.Ai.Idrak/IdrakCitedAnswerService.cs:47`) | Web research answers from its pages. Answering from the cards is still the biggest missing feature: "what did I decide about X?", with links to the cards |
| Search as a chat tool | Lets the model search the index by itself | `rag ask`, `chat --tools` | `RetrievalTools.Search` | A chat model that calls tools | M | available now | not used | Ask Maswadda could look up cards during a conversation |
| Retrieval quality | Hit rate and MRR on question and passage pairs | `rag eval` | none in the library | None | S | needs Idrak.Cli | not used | A check for search changes. The library has no such type; the formulas are short |

### Code

#### Writing and checking code

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Fill-in-the-middle completion | Completes code at the caret | library only; not a cli.md command | `FillInMiddleFormats.Create` | Qwen2.5-Coder-0.5B, about 1 GB to download (Maswadda's list) | S | available now | used (`Maswadda.Ai.Idrak/IdrakTextAssistant.cs:172`) | Already used in code cards |
| Coding agent | Reads, searches, edits files and runs commands in a folder, up to 40 rounds | `agent` | `CodingAgent`, `AgentOptions` | A chat model that calls tools | L | available now | not used | Run a coding card against a repo with approvals. Quality with tiny models is a risk |
| Coding tools | list_files, read_file, search, edit_file, write_file, run_command | `agent` | `CodingTools.All`, `CodingTools.Registry` | None | M | available now | partly used (`Maswadda.Ai.Idrak/Mcp/IdrakRepoCommandRunner.cs:36`) | run_command and list_files are used (`Maswadda.Ai.Idrak/IdrakRepoFileList.cs:22`). The read and write tools are less strict than Maswadda's: see "Often missed" |
| Command sandbox | Process or container sandbox, allowed programs, limits | `agent --sandbox` | `CommandSandboxes.Process`, `ICommandSandbox` | None | S | available now | used (`Maswadda.Ai.Idrak/Mcp/IdrakRepoCommandRunner.cs:57`) | Maswadda plugs its own sandbox (`Maswadda.App/Validation/ProcessSandboxedCommandRunner.cs:20`) into Idrak's contract. Kept after a comparison on 24 December 2026: Idrak's process sandbox checks no arguments, passes every inherited variable on (secrets too), accepts a program from a relative or tested folder on the PATH, and does not stop leftover child processes after a normal exit or when the app closes |
| Container sandbox | Runs commands inside a container | `agent --sandbox container` | `ContainerSandbox` | A container engine | M | needs Idrak.Reinforcement.Plugins | not used | Stronger isolation, but users need a container engine |
| Coding languages | Rules for C#, TypeScript, Angular and Python projects | `agent`, env variables | `CodingLanguages`, `CSharpLanguagePlugin` | None | S | available now | partly used (`Maswadda.Ai.Idrak/Mcp/IdrakRepoCommandRunner.cs:36`) | Reached through the coding tools only |
| Write approvals | Ask, allow or refuse each write | `agent` | `WritePolicies`, `AskingWritePolicy` | None | S | available now | not used | Needed if Maswadda ever lets a model edit files |

#### Code data

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Code repository to training data | Rows and proven tasks from a repo and its history | `data code` | `CodeExtractor`, `TaskFamilies` | None | L | available now | not used | None for a notes app |

### Vision

#### Image understanding

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Chat about an image | Asks a vision-language model about pictures | `chat --image`, `run --image` | `ChatImages`, `ModelImages.For`, `ImageReader.Read` | Doc: Gemma 3 from 4B up. Library also has Qwen-VL, LLaVA and IdrakVision | L | available now | not used | Describe screenshots, read whiteboards and handwriting, explain a chart. Maswadda excludes these models on purpose (Core/ModelClassifier.cs:99), so the owner must decide |
| Image options per model | For example extra crops of tall pages | `chat --vision-option` | `VisionOptions`, `Gemma3PanAndScan` | None | S | available now | not used | Only useful with a vision-language model |
| Image clean-up before reading | Grayscale, size, contrast, equalize, gamma, blur, unsharp, median, binarize and more | `chat --image-transform` | `ImageTransformPipeline.Parse` | None | S | available now | partly used (`Maswadda.Ai.Idrak/IdrakBoardRasterizerService.cs:209`) | Used for paper effects and rotation. Running it before OCR could rescue poor photos |
| Image embeddings and features | Vectors of images from an image model | `predict --features` | `ImageModel` | A trained image model | M | available now | not used | "Find similar images". No ready image model was confirmed |

#### Image models

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Classify images | Class and confidence for an image or its regions | `predict` | `ImageModels.Load`, `RegionClassifier` | A trained model | M | available now | partly used (`Maswadda.Ai.Idrak/IdrakSpatialVisionService.cs:382`) | Wired, but no model family is registered, so a hand-made rule runs instead |
| Detect objects | Boxes with labels; --threshold and --iou | `predict` | `ModelDetector.Detect`, `NonMaxSuppression` | A trained model | M | available now | partly used (`Maswadda.Ai.Idrak/IdrakSpatialVisionService.cs:243`) | Wired, but falls back to a hand-made rule |
| Segment images | A mask for each class | `predict` | `ModelSegmenter.Segment` | A trained model | M | available now | partly used (`Maswadda.Ai.Idrak/IdrakSpatialVisionService.cs:315`) | Wired for the subject cutout, but falls back to a hand-made rule |
| Check a vision model | Compares pixels, features and tokens with a reference | `vlm check` | `ImagePrefill` (parts only) | The model and a reference | S | needs Idrak.Cli | not used | None for users. Useful before adding a vision model |

### OCR and documents

#### Reading text in images

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Read text lines | A line recognizer with greedy or beam decoding | `predict` | `CrnnRecognizer.Read`, `CtcDecoders` | Qari CRNN is about 3.3 MB (Maswadda's list) | S | available now | used (`Maswadda.Ai.Idrak/Core/CrnnLineOcr.cs:100`) | Already used, greedy only. Beam decoding is one argument and may help hard lines |
| Page OCR with a vision-language model | Reads a whole page, layout included | `chat --image`, `run --image`, `tune` | `ImageReader.ReadBatch` | Gemma 3 4B or a tuned model | L | available now | not used | Handwriting and tables that the line reader misses. Needs a strong machine |
| Train a line reader | OCR training with CTC, right-to-left, bidi reading order | `train` | `LineRecognitionSettings`, `ReadingOrders` | A GPU helps | L | available now | not used | Teach it the user's own handwriting. A separate project, not an app feature yet |

#### PDF and documents

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Read and draw PDFs | Open, extract text, draw pages; measured by the bench | `bench documents` | `DocumentFormats`, `PdfDocument`, `CoverageDocumentDrawer` | None | M | newer branch only | not used | Text from PDF cards, and OCR of scanned PDFs. Maswadda has no PDF reading now |
| Write, edit, fill and sign PDFs | Creates PDFs, edits pages, fills forms, signs | `bench documents`, env variables | `DocumentWriters`, `PdfWriter`, `PdfEditor` | None | L | newer branch only | not used | Export a pad as a real PDF with selectable Arabic text |
| Redact a PDF | Really removes text, drawings and pixels under an area | `data redact` | `PdfRedactor`, `DocumentRedactions` | None | M | newer branch only | not used | Share a PDF card without its private parts |
| PDF text layout | Lines, content order or tagged order | env variables | `DocumentFiles` | None | S | newer branch only | not used | Text of PDF cards in the right reading order |

### Image generation

#### Images from text

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Image generation | Text to image. No command in cli.md; the package Idrak.Diffusion is empty | none | none in the library | Not documented | L | planned or unverified | not used | Illustrations for cards. It cannot be built on Idrak today |
| Draw text as an image | Shaped Arabic and Latin text drawn with fonts | `data synth`, `data fonts` | `TextRenderer`, `TextLayout.Layout` | None | S | available now | used (`Maswadda.Ai.Idrak/IdrakBoardRasterizerService.cs:247`) | Already used for stickers, font previews and board export |

### Audio and speech

#### Speech to text

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Transcribe a recording | Whisper and IdrakAudio; detects the language; text or JSON | `transcribe` | `SpeechModels.Load`, `ISpeechRecognizer.Transcribe` | whisper-small is about 967 MB, whisper-base about 295 MB (Maswadda's list) | S | available now | used (`Maswadda.Ai.Idrak/IdrakAudioTranscriptionService.cs:43`) | Already used |
| Subtitles | Timed segments as SRT or WebVTT | `transcribe --format srt or vtt` | `Subtitles.Srt`, `Subtitles.Vtt` | As transcribe | S | available now | used (`Maswadda.Ai.Idrak/IdrakSpatialAudioService.cs:247`, `Maswadda.Ai.Idrak/Extras/IdrakSubtitleWriter.cs:16`) | Already used for recordings and the narrated tour |
| Translate speech to English | Arabic speech to English text in one step | `transcribe --task translate` | `TranscriptionOptions.Task` | A multilingual Whisper | S | available now | not used | Tested on 24 December 2026 with synthetic Arabic speech: whisper-tiny and whisper-base wrote unrelated English for all but short greetings, also with 5 beams. whisper-small was not tested |
| Fallback for hard recordings | Tries again at higher temperatures when the text looks wrong; best-of; thresholds | `transcribe` | `TranscriptionOptions.TemperatureFallback`, `TranscriptionOptions.BestOf`, `TranscriptionOptions.NoSpeechThreshold` | None | S | available now | partly used (`Maswadda.Ai.Idrak/IdrakAudioTranscriptionService.cs:71`) | The no-speech check is on. Of 16 samples of silence and noise, whisper-tiny wrote text for 2 and whisper-base for none; before, both wrote text for all 16. The fallback and best-of are off: they made noisy Arabic worse |
| Names and spelling hint | A prompt that teaches names and terms | `transcribe --prompt` | `TranscriptionOptions.Prompt` | None | S | available now | partly used (`Maswadda.Ai.Idrak/IdrakAudioTranscriptionService.cs:70`) | Only a fixed Arabic sentence is sent. Pad and card titles were tested: names in them were spelled much better (72 wrong words of 90 fell to 26 with whisper-base), but whisper-tiny wrote the hint into noise, and it sometimes started loops. Left out |
| Beam search and long recordings | Beams, chunk length, overlap, batch of chunks | `transcribe` | `TranscriptionOptions.Beams`, `TranscriptionOptions.ChunkSeconds`, `TranscriptionOptions.MaxBatch` | More memory | S | available now | partly used (`Maswadda.Ai.Idrak/IdrakAudioTranscriptionService.cs:68`) | Beams is fixed at 1. A "more accurate" switch is easy |
| Live transcription | Microphone text that settles as you speak, with a stable and a changing part | `transcribe --live` | `LiveTranscriber.TranscribeAsync`, `LiveTranscriptionOptions` | As transcribe | M | available now | used (`Maswadda.Ai.Idrak/Voice/IdrakLiveTranscriber.cs`) | Already used, with the user's update interval and pause from Settings. The settled and the changing words are shown as one text |
| Microphone capture | Lists input devices and records | `transcribe --live --list-inputs` | `AudioCaptures.ForThisMachine`, `IAudioCapture` | None | S | available now | used (`Maswadda.Ai.Idrak/Voice/IdrakMicrophoneCapture.cs`) | Already used, with a microphone choice in Settings › General › Audio |
| Clean before transcribing | Runs an audio pipeline first | `transcribe --audio-clean`, env variables | `AudioPipeline.Parse` | None | S | available now | not used | Tested on 24 December 2026 with the dictation cleanup: wrong words rose from 167 to 177 of 420 (whisper-tiny) and from 124 to 142 (whisper-base) |

#### Text to speech

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Read text aloud | VITS and MMS voices, English and Arabic; WAV or MP3 | `speak` | `SpeechSynthesisModels.Load`, `ISpeechSynthesizer.Speak` | MMS voice is about 145 MB (Maswadda's note). Not documented in cli.md | S | available now | used (`Maswadda.Ai.Idrak/IdrakSpatialAudioService.cs:294`, `Maswadda.Ai.Idrak/Voice/IdrakReadAloud.cs:43`) | Already used |
| Speak long text in pieces | Splits long text and gives sound piece by piece | `speak --split` | `VoicedSynthesizer.SpeakStream`, `SpeechSynthesisOptions.MaxCharacters` | None | S | available now | partly used (`Maswadda.Ai.Idrak/Voice/IdrakReadAloud.cs:43`) | The quiz speaks piece by piece. The narrated tour and voice cards need the whole sound as a file |
| Voice settings | Speaker, rate, noise and seed | `speak --rate --noise` | `SpeechSynthesisOptions.Voice`, `SpeechSynthesisOptions.NoiseScale` | None | S | available now | partly used (`Maswadda.Ai.Idrak/IdrakSpatialAudioService.cs:296`) | Only the rate is offered. Models with many speakers could offer a voice list |
| Phonemizer | espeak-ng turns text into phonemes for some voices | `speak`, env variables | `EspeakNgPhonemizer` | espeak-ng program | S | available now | partly used (`Maswadda.Ai.Idrak/Extras/IdrakDeviceFitServices.cs:448`) | Only its presence is checked by AI Doctor |

#### Personal voices

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Add a voice from clips | 1 to 3 minutes of clips, with recorded consent | `voice add` | `FolderVoiceStore.Add`, `VoiceConsent` | openvoice-v2; size not documented | L | available now | not used | Notes read in the user's own voice. Consent must be asked and kept |
| Speak in an installed voice | Converts the speech to that voice; --tau | `speak --voice` | `VoicedSynthesizer`, `OpenVoiceConverter` | A speech model and openvoice-v2 | M | available now | not used | Goes with "Add a voice" |
| Manage voices | List, show and remove installed voices | `voice list`, `voice show`, `voice remove` | `FolderVoiceStore.List`, `FolderVoiceStore.Remove` | None | S | available now | not used | A small settings page, only with personal voices |
| Share voices | Export to a zip, import, or download from the hub | `voice export`, `voice import`, `voice pull` | `FolderVoiceStore.Export`, `FolderVoiceStore.Import` | None | S | available now | not used | Low. Sharing voices raises consent questions |
| Train a voice | Fine-tunes a voice on 30 to 60 minutes of speech | `voice train` | `AdversarialSynthesisTrainer.Train` | A GPU; 2,000 steps by default | L | available now | not used | Too heavy for the app |

#### Sound cleaning

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Audio pipeline | High-pass, hum removal, denoise, AGC, limiter, loudness, trim and more | `audio process` | `AudioPipeline.Parse`, `AudioProcessors` | None | S | available now | used (`Maswadda.Ai.Idrak/Extras/IdrakAudioToolsService.cs:58`) | Already used for enhance, trim and live cleanup |
| List of processors | Every processor and its options | `audio processors` | `AudioProcessors.Names` | None | S | available now | not used | Build the custom chain editor from this list, so new processors appear by themselves |
| RNNoise | Learned noise removal, live or whole file | `audio process`, env variables | `RnNoisePlugin` | About 100 KB (Maswadda's list) | S | available now | used (`Maswadda.Ai.Idrak/Extras/IdrakAudioFiles.cs:77`) | Already used when the file is installed |
| MP3 and WAV writing | Bit rate, quality, channels, low-pass | `speak`, `audio process`, env variables | `Mp3EncodeOptions`, `AudioEncoders.Get` | None | S | available now | used (`Maswadda.Ai.Idrak/IdrakAudioProcessingService.cs:70`) | Already used with default settings |

#### Sound data tools

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Convert and split recordings | Resample, split on silence, clean, write a manifest | `data audio` | `AudioSplitters.Get`, `Resampler.Resample` | None | S | available now | used (`Maswadda.Ai.Idrak/IdrakSpatialAudioService.cs:77`) | Already used to split long recordings |
| Align words to sound | Exact time of each word with a CTC model | `data audio --align` | `SpeechAlignments.Align`, `CtcAlignment.Viterbi` | A CTC speech model; no ready one is named | M | available now | used (`Maswadda.Ai.Idrak/IdrakSpatialAudioService.cs:443`) | Maswadda only groups Idrak's label times into words. Without a CTC model, word times are estimates |
| Log-mel features | Spectrogram features as .npy | `data mel` | `AudioFeatureExtractors.Create`, `LogMelFeatures` | None | S | available now | used (`Maswadda.Ai.Idrak/Extras/IdrakSpectrogramService.cs:62`) | Already used for the spectrogram view |

### Video

#### Video

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Video understanding or generation | No command in cli.md; the package Idrak.Video is empty | none | none in the library | Not documented | L | planned or unverified | not used | None today |

### Training and fine-tuning

#### Fine-tuning a chat model

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Tune with adapters | LoRA, QLoRA, DoRA; trains, evaluates, chats, exports | `tune` | `FineTuner`, `FineTuningSession`, `ConversationTuning` | A GPU for useful speed | L | available now | not used | A personal writing style, or better Arabic tags. Best done outside the app first |
| Learn from preferences | DPO, ORPO and SimPO losses | `tune --loss`, `reinforce` | `PreferenceLosses`, `PreferencePairs` | As tune | L | available now | not used | Arena blind votes are preference pairs, so they could train a model later |
| Tune on images | Vision-language tuning, projector included | `tune --images` | `TuningVision`, `TuningImages` | A vision-language model and a GPU | L | available now | not used | OCR of the user's own handwriting. Heavy |
| Tune on sound | Audio-language and transcript tuning | `tune --audio` | `IAudioTuningPart` | An audio-language model and a GPU | L | available now | not used | None soon |
| Classify by scoring choices | Picks the most likely answer from a fixed list; class balance | `tune --choices --balance` | `AnswerScorer`, `AnswerChoice` | A chat model | M | available now | not used | Tried for card tagging, and it was worse: 8 of 20 cards right against 12 with JSON (Qwen3-0.6B), 15 against 18 (Qwen3-1.7B). Test again with a larger or tuned model |
| Tuning settings file | Writes a commented tune.json | `tune init` | none in the library | None | S | needs Idrak.Cli | not used | None for the app |

#### Other ways to train

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Reinforcement learning of a chat model | GRPO, PPO, REINFORCE on prompts, coding or C# tasks | `reinforce` | `ReinforcementTrainer`, `LanguageModelPolicy` | A GPU | L | needs Idrak.Reinforcement | not used | None for a notes app |
| Reinforcement learning on numeric tasks | Bandit, cart-pole and others, with DQN | `reinforce` | `OffPolicyTrainer` | Small | L | needs Idrak.Reinforcement | not used | None |
| Distil a big model into a small one | From probabilities, answers or on the fly | `distill` | `DistillationTeachers.FromModel`, `OnPolicyDistiller` | Two models and a GPU | L | available now | not used | A tiny model that is better at Maswadda's own tasks. A research project |
| Train a small network | CSV or images: classify, segment, detect | `train` | `Trainer`, `NetworkBuilder` | Small | L | available now | not used | A checkbox and symbol classifier would replace the hand-made rule |
| Image training extras | Augmentations, focal, dice and GIoU losses, mIoU, COCO and VOC metrics | `train` | `VisionLosses`, `VisionMetrics`, `Mosaic` | None | M | available now | not used | Only with image training |
| Resume a run | Continues from the last checkpoint | `resume` | `Trainer` | None | S | available now | not used | Only with training |
| Training history | Lists, shows and compares runs | `runs list`, `runs show`, `runs compare` | `TrainingHistory` (parts only) | None | S | needs Idrak.Cli | not used | Only with training |
| Use a trained model | Runs a .ikm package on new data | `predict` | `Predictor.Load` | Small | M | available now | not used | Runs a small trained model, for example a card classifier |
| Package a model | Network, weights, scalers and tokenizer in one .ikm file | `package` | `ModelPackage`, `ModelPackageWriter` | None | S | available now | not used | Ships a small trained model with the app |

#### New models from scratch

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Create a model | Llama, Mistral, Qwen or Gemma shapes, with vision or audio parts | `create` | `PretrainedModel.Create` | Any size | L | available now | not used | None |
| Model spec file | Writes a commented spec | `create init` | none in the library | None | S | needs Idrak.Cli | not used | None |
| Pretrain a model | Trains all weights on token files and records, in stages | `pretrain` | `Pretrainer`, `PretrainingSources` | A strong GPU | L | available now | not used | None |
| Train speech models | Whisper fine-tuning in a language, or speech synthesis | `pretrain` | `SpeechTrainer.Train`, `SpeechSynthesisTrainer.Train` | A GPU | L | available now | not used | A better Arabic-dialect Whisper, trained outside the app |
| Pretraining settings file | Writes a pretrain.json | `pretrain init` | none in the library | None | S | needs Idrak.Cli | not used | None |
| Demo training | Trains a tiny sample in seconds | `demo` | none in the library | Tiny | S | needs Idrak.Cli | not used | None |

#### Several machines

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Cluster setup | Builds and inspects a topology file | `cluster init`, `cluster inspect` | `TopologyBuilder`, `TopologyInspection` | Several devices | L | needs Idrak.Cluster | not used | None: Maswadda is a one-machine app |
| Cluster simulation | Runs and replays training on a simulated cluster | `cluster sim`, `cluster replay` | `InProcessCluster`, `ClusterReplay` | One machine | L | needs Idrak.Cluster | not used | None |
| Cluster runs | Starts the ranks of this machine | `cluster start` | `LocalhostCluster` | Several devices | L | needs Idrak.Cluster | not used | None |
| Link speed | Measures and fits link speeds | `cluster bench`, `cluster calibrate` | `LinkBench`, `LinkCalibration` | Several devices | L | needs Idrak.Network, Idrak.Cluster | not used | None |
| Transports | Lists how devices can exchange data | `transports` | `Transports`, `TransportCapabilities` | None | S | available now | not used | None |
| Cluster dashboard | Web page for cluster runs | `cluster ui` | none in the library | Several devices | L | needs Idrak.Cli | not used | None |

### Data preparation and synthetic data

#### Datasets

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Get datasets | From the Hugging Face hub, GitHub, Kaggle, Zenodo or a link | `data` | `DatasetSources`, `Downloader` | Disk space | M | available now | not used | None for users. Maswadda uses only the model download |
| Look at and check data | First rows, columns, shape checks | `data preview`, `data validate` | `DataFiles`, `ChatRows` | None | S | available now | not used | Preview of a CSV or Parquet file card |
| Data statistics | Lengths in characters, words and tokens | `data stats` | `DatasetRows` | None | S | available now | not used | Low |
| Convert data | CSV, JSON Lines, JSON; Parquet is read only | `data convert` | `DataFileFormats`, `ParquetFile` | None | S | available now | not used | Import a table file into a table card |
| Remove duplicates | Exact or near duplicates of rows | `data dedupe` | `DeduplicationOptions` | None | S | available now | not used | Low: the duplicate finder compares cards by meaning, which is a better fit |
| Split, sample and mix | Train and test files, samples, weighted mixes | `data split`, `data sample`, `data mix` | `DataSplit`, `DatasetRecipe` | None | S | available now | not used | None without training |

#### Made-up data

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Random text | Arabic or English pages, lines or words | `data text` | `RandomTextSources.Get`, `RandomText.Documents` | None | S | available now | used (`Maswadda.Ai.Idrak/Extras/IdrakTextToolsService.cs:387`) | Already used for placeholder text |
| Font check | Characters, layout features and shaping of fonts | `data fonts` | `FontFormats.Read`, `OpenTypeFeatures.Of` | None | S | available now | used (`Maswadda.Ai.Idrak/Extras/IdrakImageToolsService.cs:191`) | Already used in the font preview |
| Font maps for old fonts | Draws legacy and handwriting fonts correctly | `data synth`, `data fonts`, env variables | `FontMaps` | None | S | available now | not used | Could show old Arabic fonts correctly. Not verified in Maswadda |
| Scan-looking pages | Pages with layouts, stamps and handwriting, with their answers | `data synth` | `SyntheticPages.Write` | None | M | available now | not used | Test pages for OCR checks. The PDF output options are only on the newer branch |

#### Preparing text for training

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Train a tokenizer | BPE, unigram or WordPiece, with Arabic clean-up | `data tokenizer` | `TokenizerTrainers.Get` | None | M | available now | not used | None |
| Token files | Text to ids for pretraining | `data tokens` | `TokenFileWriter.Write` | None | S | available now | not used | None |

### Models, quantisation and formats

#### Getting models

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Download a model | From the hub, with resume and revisions, GGUF by tag | `pull` | `HuggingFaceModels.DownloadFolderAsync`, `HuggingFace.DownloadFileAsync` | The model's size | S | available now | used (`Maswadda.Ai.Idrak/Core/IdrakModelDownloader.cs:126`) | Already used |
| Search the hub | Only models that Idrak can load | `search` | `PretrainedArchitectures.Names`, `GgufArchitectures.Names` (parts only) | None | M | needs Idrak.Cli | not used | Find models inside Settings instead of typing a repository name. The search code is in the command line, so it must be copied or moved |
| Hub tokens | Stores Hugging Face, GitHub or Kaggle tokens | `login`, `logout` | none in the library | None | S | needs Idrak.Cli | not used | Needed only for private or gated models such as Gemma |
| List and remove cached models | Sizes, formats and last use | `list`, `rm` | none in the library | None | S | needs Idrak.Cli | partly used (`Maswadda.Ai.Idrak/IdrakAiModelSetupService.cs:184`) | Already covered: Maswadda lists and removes models in Idrak's cache with its own code |
| Short names | Aliases with weight and cache formats | `alias set`, `alias list`, `alias rm` | none in the library | None | S | needs Idrak.Cli | not used | None: Maswadda has slots and tiers |

#### Knowing a model

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Model facts | Family, parameters, context, template, licence | `show` | `DecoderSpec`, `PretrainedModel.Spec` | None | S | available now | partly used (`Maswadda.Ai.Idrak/Core/ModelClassifier.cs:53`) | Only the family and size are read |
| Memory plan | Memory per cache format against each device | `memory` | `ModelMemory.KeyValueCacheBytes`, `AutoWeights.PlacementRequest` | None | S | available now | used (`Maswadda.Ai.Idrak/Core/IdrakLoadPlanner.cs:98`) | Already behind "Will it run here?" |
| Inspect a file | Tensor names, shapes and metadata | `inspect` | `GgufFile.Open`, `SafeTensorsReader.Open` | None | S | available now | not used | Low |
| Verify a download | Sizes, SHA-256 against the hub, unreadable or broken values | `verify` | `SafeTensorsReader.Open` (parts only) | None | S | needs Idrak.Cli | not used | "Repair model" when a download is damaged. The check is command-line code over library readers |
| Compare two checkpoints | Which tensors differ | `diff` | none in the library | Two models | S | needs Idrak.Cli | not used | None |

#### Changing a model

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Merge an adapter | LoRA or DoRA into the base model | `merge` | `PretrainedOptions.MergeAdapter`, `PretrainedModel.SaveHuggingFace` | The model's size | S | available now | not used | Only after tuning |
| Convert GGUF to a folder | To Hugging Face layout; no GGUF writer | `convert` | `PretrainedModel.SaveHuggingFace` | The model's size | S | available now | not used | None |
| Smaller weights | int8, int4 or bf16 weights at load | `chat -w`, `run -w`, env variables | `PretrainedOptions.Weights` | About one byte a weight for int8, half for int4 | S | available now | not used | Weights stay as the file stores them. `PretrainedOptions.Weights` writes a smaller type (q4_k, q8_0) when the app asks |
| Smaller cache | float32, float16, int8 or bfloat16 key and value cache | `chat --kv`, `run --kv`, env variables | `KeyValueFormat.Int8` | int8 is about a quarter of float32 | S | available now | used (`Maswadda.Ai.Idrak/IdrakModelHost.cs:111`) | Already used everywhere |
| ONNX import and export | To and from ONNX | `onnx import`, `onnx export` | `OnnxImport.Load`, `OnnxExport.For` | The model's size | M | available now | not used | Would open small ONNX models, if their operations are supported. Not verified for any model |
| ONNX check | Compares Idrak with ONNX Runtime | `onnx check` | `OnnxModule` | The model's size | S | needs Idrak.Onnx.Runtime | not used | Only with ONNX import |

### Serving, agents and MCP

#### Serving models

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Local model server | Chat API and OpenAI-style API on one port; images, keys, metrics | `serve` | `IdrakEndpointExtensions`, `ChatApiOptions` | The models served | L | needs Idrak.AspNetCore | not used | Other apps could use Maswadda's loaded model. Embeddings and JSON-schema output are not served |
| Web chat page | A small chat page in the browser | `ui` | none in the library | As serve | M | needs Idrak.Cli | not used | None: Maswadda has its own window |
| Manage a running server | Loaded models, load, unload, stop | `server ps`, `server load`, `server unload`, `server stop` | none in the library | None | S | needs Idrak.Cli | not used | None. Settings already list and unload the loaded models |
| API keys | Makes, lists and removes server keys | `server keys add`, `server keys list`, `server keys rm` | none in the library | None | S | needs Idrak.Cli | not used | Only with a model server |
| Call and check a server | Sends a request; checks reachability and speed | `api`, `ping` | none in the library | None | S | needs Idrak.Cli | not used | None |
| Keep models loaded, then unload | Keep-alive with leases and a limit of loaded models | `serve --keep-alive` | `ModelHost`, `KeepAlive` | The loaded models | S | available now | used (`Maswadda.Ai.Idrak/IdrakModelHost.cs:93`, `Maswadda.Ai.Idrak/Voice/IdrakVoiceHost.cs:16`) | Every model and voice is held by it since 24 December 2026. Maswadda maps its settings to the keep-alive and adds what Idrak lacks: the CPU when a GPU load fails, and a notice when a model unloads. No limit of loaded models is set |

#### Tools for models

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Tools in a chat | The model calls functions while answering | `chat --tools`, `agent` | `ConversationBuilder.Tool`, `ToolRegistry` | A chat model that calls tools | M | available now | not used | Ask Maswadda asks for JSON text and repairs it. Real tool calls were tested and planned worse: see "Often missed" |
| MCP tools in a chat | The model uses the tools of an MCP server | `chat --mcp` | `McpTools.ConnectAsync`, `McpToolSource` | As above | M | available now | partly used (`Maswadda.Ai.Idrak/IdrakMcpToolHubService.cs:45`) | Servers are connected, but only the user and web research call their tools; the model does not |
| List and test tools | Names, parameters, sample calls | `tools list`, `tools test` | `ToolProviders.FromMethods`, `ToolRegistry` | None | S | available now | partly used (`Maswadda.Ai.Idrak/IdrakMcpToolHubService.cs:97`) | Built-in web tools use the same registry |
| Web page tool | Fetches a page for the model | library only; not a cli.md command | `WebTools.Fetch` | None | S | available now | used (`Maswadda.Ai.Idrak/IdrakMcpToolHubService.cs:98`) | Already used |
| MCP server | Serves tools over standard input/output or HTTP, with a token | `mcp serve`, `serve --mcp` | `McpHost.StartAsync`, `McpServerTransports` | None | S | available now | used (`Maswadda.Ai.Idrak/Mcp/IdrakMcpServerHost.cs:78`) | Already used: Maswadda is an MCP server |

### Devices and performance

#### Devices

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Device list | Every device, its memory and what it can run | `devices` | `DeviceListing.All`, `DeviceListing.Describe` | None | S | available now | used (`Maswadda.Ai.Idrak/Core/DeviceSelector.cs:41`) | Already used in Settings |
| Device proof | Each device proves its operations against the CPU | `devices --prove`, env variables | `DeviceProof` | None | S | newer branch only | not used | Stops a bad driver from giving wrong answers. AI Doctor tests one matrix product only |
| Health check | What works and what to fix | `doctor` | none in the library | None | S | needs Idrak.Cli | partly used (`Maswadda.Ai.Idrak/Extras/IdrakDeviceFitServices.cs:333`) | Maswadda has its own AI Doctor |
| Machine report | Devices, tests and speed in one file | `report` | none in the library | None | S | needs Idrak.Cli | not used | Low. A copyable report would help bug reports |
| Android setup | Prepares a phone | `setup android` | none in the library | None | S | needs Idrak.Cli | not used | None: Maswadda is a Windows app |

#### Fitting bigger models

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Split a model between GPU and CPU | Some layers on the GPU, the rest on the CPU | `run --device-layers`, env variables | `WeightPlacements.Get`, `PretrainedOptions.DeviceLayers` | Lets a model exceed GPU memory | S | available now | used (`Maswadda.Ai.Idrak/Core/IdrakLoadPlanner.cs:117`) | Idrak decides at load; Maswadda shows the plan |
| Mixture-of-experts placement | Keeps busy experts on the GPU | `run --moe-experts`, env variables | `ExpertPlacements`, `PretrainedOptions.ExpertPlacement` | Lets a big mixture model run | S | available now | not used | Low: no such model is in Maswadda's list. Idrak's default is automatic |
| Load layers on first use | A model starts at once | env variables | `PretrainedOptions.LazyLayers` | Same total memory | S | available now | not used | Faster first answer after start. Not measured here |
| Long prompts in pieces | Reads a long prompt in parts to save memory | env variables | `GenerationOptions.PrefillChunk` | Lowers the peak | S | available now | not used | Automatic by default. No work needed |
| Memory and thread limits | Caps on GPU and CPU memory and threads; offload | env variables | `ComputeResources.CpuMemoryLimit`, `ComputeResources.GpuMemoryLimit` | None | S | available now | partly used (`Maswadda.Ai.Idrak/Extras/IdrakDeviceFitServices.cs:281`) | Eco mode sets the CPU limits. A GPU limit would leave room for games and design tools |

#### Speed tuning and diagnosis

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Kernel tuning | Measures the best kernels once and keeps them | `tuning show`, env variables | `MeasuredChoices` | None | S | available now | not used | Automatic. No work needed |
| Kernel list | Which kernel each operation runs | `kernels`, `kernels dump` | `Kernels.Chain` | None | S | available now | not used | None |
| Live telemetry | Events of a run, shown or saved | `trace` | `Telemetry.Subscribe` | None | S | available now | partly used (`Maswadda.Ai.Idrak/Mcp/IdrakMcpServerHost.cs:74`) | Only MCP events are read. Loading and generation events could feed the activity panel |
| Cache sizes and clean-up | Models, tuning and kernels | `cache info`, `cache clear` | `ComputeResources.CacheFolder` | Frees disk space | S | available now | partly used (`Maswadda.Ai.Idrak/Extras/IdrakDeviceFitServices.cs:457`) | AI Doctor shows the size. There is no button to clear it |
| Settings and variables | Shows, saves and resets settings; profiles | `env`, `env set`, `env unset`, `env reset`, `init`, `config get`, `config set`, `config unset`, `config list` | none in the library | None | S | needs Idrak.Cli | not used | None: Maswadda has its own settings |

### Evaluation and design

#### Measuring

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Speed of a model | Tokens a second, memory, saved baselines | `bench` | `GenerationStats.TokensPerSecond`, `ThroughputClock` | The model | S | available now | partly used (`Maswadda.Ai.Idrak/IdrakTextAssistant.cs:186`) | Live speed is shown. There is no saved benchmark to spot slowdowns |
| Answer quality | CER, WER, number, exact, contains and F1 | `eval` | `TuningMetrics.Find`, `ChatEvaluation.Run` | The model | S | available now | used (`Maswadda.Ai.Idrak/Arena/IdrakTextMetrics.cs:50`) | Already used in the model arena |
| Perplexity | How expected a text is for a model | score (perplexity in Maswadda's version) | `Losses.TokenLogProbabilities` | The model | S | available now | not used | None for users |
| Where the time goes | Time per layer, operation and kernel | `profile` | `ProfileSession`, `GpuProfiler` | The model | S | available now | not used | For developers only |
| Check against a reference | Tokens, templates and answers against transformers | `check` | none in the library | The model and a reference | S | needs Idrak.Cli | not used | For developers only |

#### Designing networks

| Feature | What it does | Command | Library | Model and memory | Work | Availability | Maswadda | Benefit to Maswadda |
|---|---|---|---|---|---|---|---|---|
| Suggest a network | Designs a network and its training setup for a data set | `suggest` | none in the library | None | S | needs Idrak.Cli | not used | None |
| Explain and draw a network | Layers, shapes, cost; text, Mermaid or SVG | `explain`, `viz` | `NetworkBuilder` (parts only) | None | S | needs Idrak.Cli | not used | Low: a diagram card from a network file |
| Project templates | Console, web API, RAG or plug-in projects | `new` | none in the library | None | S | needs Idrak.Cli | not used | None for users |

## Differences between the reference and Maswadda's version

If you follow `cli.md` with a tool built from Maswadda's version, these parts do not match:

- **Commands that do not exist yet:** `bench documents` and `data redact`. `score` exists under its old name, `perplexity`.
- **Options that do not exist yet:** `devices --prove`; `data synth --dpi`, `--pdf-fonts`, `--pdf-images` and `--pdf-pages`; `data code --move-wait`; `bench --fill-rounds` and `--fill-full-every`; `score --score-from`; and in `trace`: `--stacks`, `--focus`, `--by-thread`, `--slices` and `--all-frames`.
- **Weight types:** the reference uses names such as `q4_k` and `q8_0` after `-w`. Maswadda's version uses `int8`, `int4` and `bf16`.
- **Commands only in Maswadda's version:** `families`, `formats`, `overrides`, `plugins list` and `quantize` (packs a model as int8, int4 or bf16). They are not in `cli.md`.
- **Default device:** Maswadda's version picks CUDA first, and uses Vulkan or HIP by default only when a variable says so. The branch picks the fastest proven device.
- **Plug-ins:** Maswadda calls `TextPlugins`, `VisionPlugins` and `AudioPlugins`. The branch registers families in another way, so a package update will need a change there.

## Not confirmed

- No speed, quality or memory claim was measured, except where a row gives a test. The benefits are judgements from reading the code.
- `cli.md` gives almost no model sizes or memory needs.
- Option checks were text searches of the command-line source. They show that an option exists, not that it works the same way.
- No ready model was confirmed for: re-ranking in Arabic, word alignment (CTC), questions about sound, or image classification, detection and segmentation. Idrak has the code, but a model must be found or trained.
- Idrak has no forced JSON output, no GGUF writer, no image generation and no video. The packages `Idrak.Diffusion` and `Idrak.Video` hold no source code in either version.

## Coverage

`cli.md` has 136 commands. 131 are in the tree, some of them grouped in one line. Five are left out because they are not AI features: `version`, `completion`, `update`, `test` and `shell`. Environment variables are covered by group (devices, memory, tuning, sound, fonts, documents, sandbox, code, reinforcement learning, cluster), not one by one.
