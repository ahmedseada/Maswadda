# AI layer: integration notes (wave 2, E1 ai-core)

How the UI owners hook into the AI layer. Every AI port lives in `src/Maswadda.Application/Ports`; the Idrak adapters
are registered by `AddMaswaddaIdrakAi()`, and the NoOp defaults by `AddMaswaddaInfrastructure()`.

## 1. Hybrid search in Quick Open (B1, L3.08)

Port: `IHybridSearchPort` (`AiSearchPorts.cs`).

```csharp
HybridSearchResult r = await _search.SearchAsync(query, top: 30, boardId: null, ct);
// r.Hits: HybridSearchHit(BoardId, ItemId, ItemType, Title, Snippet, Score, KeywordRank, VectorRank), best first
// r.Mode: Hybrid (BM25 + embeddings, RRF k=60) or KeywordOnly
// r.Notice: show it as a one-line hint under the results when not null
//           (e.g. "Search by meaning is using keyword search only because AI is turned off.")
```

- Searches every pad (pass `boardId` to limit to one). Results already exclude Secret cards and use each card's plain
  text, never raw JSON.
- `Snippet` is about 140 characters around the first query word; highlight the query words in it yourself.
- `KeywordRank`/`VectorRank` are 1-based (null when that half did not find the card). A hit with only `VectorRank` is a
  "found by meaning" match: label it so.
- Debounce typing (about 200 ms) and pass a `CancellationToken`; cancel the previous search on each keystroke.
- The first search loads the cards of every pad (once); later card saves, edits and deletes reach the index through the
  decorated `ICanvasItemRepository` (no wiring needed). The embedder loads only when a search runs with AI on.
- Status for a small indicator: `_search.Status` (`IndexedCards`, `Mode`, `EmbeddingModel`, `IsBuilding`, `IsPaused`,
  `PendingChanges`) and the `StatusChanged` event. `PauseIndexing()` / `ResumeIndexing()` pause card changes (rule 8);
  the setting `EnableSearchIndexUpdates` does the same. The AI models control already shows the status and a
  Pause/Resume button.
- Empty query: Quick Open shows recent/pinned pads itself; do not call the search.

## 2. "Can this AI feature run here?" on buttons and tooltips (B1, F)

Port: `IAiFeatureReadinessPort` (`AiModelSetupPorts.cs`), features in `Maswadda.Application.Ai.AiFeatureCatalog`.

```csharp
AiFeatureReadiness r = _readiness.Check(AiFeatureId.Translate);
button.IsEnabled = r.CanRun;        // Ready, or ReadyWithFallback
button.ToolTip   = r.Message;       // the plain reason when it cannot run, and the fix
// r.Fix: AiFixAction(Kind: TurnOnAi | TurnOnFeature | DownloadModel | SwitchTier | UseTinyAlternative | OpenSettings,
//                    Label, ModelKey, Tier) – offer it as a link ("Download whisper-base (281 MB)")
_readiness.ReadinessChanged += Requery;   // settings, models or tier changed
```

Map each action descriptor to its `AiFeatureId` (Summarize, Rewrite, SuggestBullets, Translate, AutoTitle,
CodeCompletion, AutoTag, MindMap, BranchReply, ScratchpadToCode, WebSummary, Transcribe, LiveDictation,
TimestampedTranscript, TextToSpeech, WordAlignment, ImageOcr, PdfText, HybridSearch, CleanAudio, BatchEnrichment).
The same check runs inside every AI port before it does anything, so a call that cannot run returns
`AiResult.NotConfigured(message)` with that message (and `MissingModelKey` when a download fixes it).

## 3. The AI models control (B2)

`src/Maswadda.App/Controls/AiModelsSetupControl.xaml`: drop `<controls:AiModelsSetupControl/>` into Settings → AI &
Models. It brings its own view model (`AiModelsSetupViewModel`, registered in `App.xaml.cs`) and reads models and
devices only when it becomes visible. It owns: the model tier, device choices (global and per model slot), linked model
folders, downloads/removal, loaded models and the search index status. The Settings page should therefore not show
rows for `PreferredIdrakDevice`, `TextModelDevice`, `VisionModelDevice`, `SpeechModelDevice`, `EmbeddingModelDevice`
(legacy; superseded by `AiDevice`/`AiSlotDevices`), `ModelTier`, `LinkedModelFolders` or `AiSlotDevices`.
Settings rows still needed on the page: `EnableAiFeatures`, the feature switches (`EnableSmartSummariesAndRewrite`,
`EnableVoiceTranscription`, `EnableImageAndPdfOcr`, `EnableLocalRagSearch`, `EnableBatchDropEnrichment`,
`EnableSearchIndexUpdates`), `KeepTinyModelsWarm` (opt-in), `HeavyModelIdleMinutes`, `AiMaxCpuThreads` (0 = automatic:
all cores but one), `IdrakModelsDirectory` (an optional extra folder; Idrak's caches are always searched).
Save settings with `_settingsService.Current with { … }` so the control's settings survive a page save.

## 4. Results are reviewed before they reach a card (rule 8)

`BoardViewModel.ReviewAiResultAsync` shows each AI result (transcript, OCR text, summary, bullets, code completion,
translation, title, rewrite, tags, background extraction) with Apply / Discard before anything changes. A richer diff
view can replace the dialog in that one method.

## 5. Background text extraction queue (B1/C, L2.21)

Off by default (`EnableBatchDropEnrichment = false`). When on, `IBatchEnrichmentQueuePort` exposes `PendingItems`,
`Pause()`, `Resume()`, `Cancel(itemId)`, `CancelAll()` and `CurrentProgress.IsPaused/PauseReason`; show them as a
visible queue. Eco mode (`IEcoModePort.ShouldDeferBackgroundWork`) holds the queue on battery.

## 6. Devices (what this Idrak version really supports)

- Real: any single device per model (CPU, each CUDA, Vulkan or HIP device), a different device per model slot, and a
  decoder split between one GPU and the CPU when it does not fit the GPU (`PretrainedOptions.WeightPlacement = "auto"`).
- Not available: splitting one model across several GPUs (Idrak only does that through pipeline stages over a cluster
  transport, not in-process inference).
- Auto: tiny models on the CPU; larger models on the available GPU with the most memory that fits; otherwise the CPU.
  A device that is missing or fails to start falls back to the CPU and the readiness message says why.
