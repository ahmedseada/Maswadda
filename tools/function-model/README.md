# Function model: exam, training data and results

A small Qwen3 with a LoRA adapter that picks and calls Maswadda's functions, while the larger models keep the chat and the
writing (feature R5). Idrak trains and runs every model. This folder holds data, plain compare rules and the commands.
The app uses the trained model when the user picks it for the agent; this folder itself is not part of the app.

**Status:** Qwen3-1.7B with the adapter gets 193 of 223 exam requests right, the 8B without one 170. Not run yet: the 40
requests of the pad agent's own test, rewards, compressed weights, the CPU, and the model loaded beside the 8B.

## Files

| File | What it is |
|---|---|
| `exam.py`, `exam.jsonl` | 223 requests with keys, 67 Arabic. Written before any training; two cards corrected later (see Known faults). Do not change |
| `tuning.py`, `tuning.jsonl` | 50 requests, 20 Arabic, for choosing settings |
| `new_tools.py`, `new-tools.json` | 12 proposed functions. The nine of the pad agent come from the product unchanged |
| `examples.py`, `words_en.py`, `words_ar.py` | Makes training requests; drops those that share five words in a row with a held-out request |
| `runner/` | Asks a model, scores a log, and plays examples through the product's own tools |
| `rewards/` | The reward rule for `idrak reinforce`. It builds, but has never been run |
| `check_key.py` | Makes a perfect log to test the scorer |

The scoring rule is written at the top of `runner/Score.cs`.

## Exam

No thinking, all 21 functions offered, NVIDIA RTX 5050 Laptop 8 GB. The adapter was asked once, after it was chosen on the tuning set.

| Model | Right of 223 | English of 156 | Arabic of 67 | Right function | Right values |
|---|---|---|---|---|---|
| Qwen3-0.6B | 78 | 61 | 17 | 118 | 78 of 118 |
| Qwen3-1.7B | 114 | 85 | 29 | 145 | 114 of 145 |
| **Qwen3-1.7B with the adapter** | **193** | **140** | **53** | **199** | **193 of 199** |
| Qwen3-8B Q4_K_M | 170 | 122 | 48 | 189 | 170 of 189 |

43 requests are right only with the adapter, 20 only with the 8B (sign test p = 0.005). The adapter is worse at editing cards
(11 of 20, the 8B 19) and still misses finished tasks (13 of 18, the 8B 7). Twice it deleted a whole card when asked to change a line of it.

## Speed and memory

The same 12 tuning requests, one after the other on the same card.

| Model | Seconds, median | Card memory at most |
|---|---|---|
| 1.7B, no adapter | 1.0 | 5,464 MiB |
| 1.7B, adapter merged while loading (`--adapter`) | 3.8 | 6,628 MiB |
| 1.7B, merged first with `idrak merge` | 0.8 | 5,444 MiB |
| 8B Q4_K_M | 1.5 | 6,294 MiB |

Use the merged folder: it made the same calls in all 12.

## Training

`idrak tune train`, rank 16, alpha 32, 80 rows a part, each part going on from the adapter before. Learning rate 2e-4 for parts 1 to 3,
1.5e-4 for parts 4 to 10; it falls to half within each part.

| Tuning set, 1.7B | Right of 50 | English of 30 | Arabic of 20 |
|---|---|---|---|
| no adapter | 22 | 15 | 7 |
| part 4 (320 rows) | 35 | 23 | 12 |
| **part 8 (640 rows, 68 min), chosen** | **43** | **25** | **18** |
| part 10 (800 rows) | 39 | 22 | 17 |

Qwen3-0.6B with 350 rows got 26 and was not taken further.

## Known faults

- Corrected before any adapter was scored on the exam: requests 3 and 115 ("remove the colour") used cards without a colour,
  so doing nothing counted as right. The cards now have one. The model never sees a colour, so the earlier answers were
  scored again, not asked again: 0.6B 79 to 78, 1.7B 115 to 114, 8B 170 as before.
- The mistakes on the tuning set were read after the first 0.6B adapter and after part 4. The change to several requests per row
  followed that reading; its reason was training speed.
- The exam and the training examples have the same author. Requests of real users may score lower.
