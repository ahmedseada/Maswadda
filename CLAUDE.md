# Maswadda rules

## Idrak does the AI. Maswadda only calls it.

Idrak is the owner's own AI library, and Maswadda uses it as packages. On 23 December 2026 agents added Idrak, then
wrote their own versions of what it already does: device choice, weight formats, memory-fit checks, JSON repair. That
wasted the owner's day, and the owner was not told. Do not repeat it.

**Never implement an AI feature without Idrak.** No exceptions. Every model is found, downloaded, loaded, run and placed
on a device by Idrak: no other AI library, no online AI service, no own model code, download code or stand-in for a model.
If Idrak cannot do it, the feature is not built until Idrak can.

**Nothing AI starts without Idrak.** Before an agent or anyone else starts an AI feature, show the owner a table: each step
of the feature, the Idrak API that does it (confirmed in Idrak's source), and what Maswadda adds. If one step has no Idrak
API, the feature does not start. Wait for the owner's yes. Listing the APIs while the work starts is not asking.

**Before merging any branch or worktree, check it against these rules.** Read the whole diff, not only the report:

- Every AI step calls Idrak: running, downloading, choosing the device and the weights, checking memory, embedding, comparing.
- No new AI library, online AI service, model download, similarity or memory maths, or model chooser of Maswadda's own.
- No fallback that answers without a model while looking like AI.
- The rule tests pass, and `docs/MASWADDA-AI-FEATURES.md` names the Idrak API of every feature it lists.

If one check fails, do not merge: send the branch back or drop it, and tell the owner. Tell the owner the result of the
check with every merge.

**Hooks enforce this** with `tools/idrak-rules/check.py`: when an agent starts, when code is written, when an
agent finishes, and before a git merge. Work must not be built first and removed later, so the plan is checked first.
Every agent's brief needs a line `AI features: S2, W9` with IDs from the list, or `AI features: none`. With IDs it also
needs a part `Idrak steps:`, one `- step: ` line per step with the Idrak API in backticks; the check looks each one up in
Idrak's source. Lines that start with `- Maswadda:` are only for screens, saving and plain rules, never for AI. Write
`AI features: none` only when the work touches no AI. The check finds only what a script can see, so the plan and the
diff must still be read. Never weaken or go around it without the owner's yes.

**Before writing any AI code** (text, search, speech, vision, OCR, documents, model loading, devices, tools, MCP):

1. Look the capability up in `docs/IDRAK-FEATURES-CLI.md` and `docs/IDRAK-FEATURES-APPLICATIONS.md`.
2. Confirm the type and its options in Idrak's source, at the commit in `IdrakVersion`
   (`src/Maswadda.Ai.Idrak/Maswadda.Ai.Idrak.csproj`):
   `git -C D:/Projects/Idrak grep <term> <commit> -- src docs`. Read only: do not edit Idrak or switch its branch.
3. Tell the owner which Idrak API you will use, before you write the code.

**Do not write a single character of what Idrak already does.** The only exception is an override: a setting or a part
passed to Idrak through its own API, or something measured to do better than Idrak's default. Idrak still runs the feature.
An override never replaces Idrak or goes around it. Put it in the plan, with the Idrak default it changes and the
measurement, before writing it. Check these rules before doing anything, not after.

**When Idrak has it,** call it. Maswadda's side is a thin adapter: map the inputs, the result and the errors. Do not
copy, wrap in new logic, or second-guess Idrak's decisions and defaults.

**When Idrak lacks it, or it seems broken or unsuitable,** stop and ask the owner. Say what you searched for, what is
missing, and what Idrak would need. Never write a replacement in Maswadda. Do not remove an Idrak integration without the
owner's yes.

**Build each AI feature once, for any model size and any hardware.**

- It works with whichever model the user has chosen or installed, from tiny to huge. Do not write a version per size, and
  do not hold a feature back because a bigger model does it better.
- When several models can do the job, let the user choose, and say honestly what each costs in speed, memory and quality.
  Never hide or block a bigger model that Idrak can run. Nothing downloads without the user's click.
- Do not plan, limit or describe a feature by one GPU or one computer, the owner's included. Idrak judges the machine it
  runs on.
- In documents, say what a model needs in general, record results per model size, and name the test machine beside every
  measured number.

**When you report,** list the Idrak APIs used, any AI logic written in Maswadda and why Idrak could not do it, and
anything not finished or not tested. If you found an Idrak feature that would help, say so.

**`docs/MASWADDA-AI-FEATURES.md` lists only features that Idrak does.** When you add, change or remove one, update it in the
same commit: its box, its
details and the totals. Tick a box only when the user can reach the feature in the app, and say whether it was checked
with a real model or only by tests. Name features by their ID from that list.

**When you hand work to another agent,** put this section in its instructions.

Existing duplicates are listed under "Often missed" in both documents. Do not extend them or copy their pattern.
