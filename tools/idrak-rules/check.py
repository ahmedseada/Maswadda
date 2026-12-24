"""Checks a branch against the Idrak rules in CLAUDE.md. Used by the Claude Code hooks in .claude/settings.json.

  check.py start             PreToolUse hook on Agent: checks the brief's features against the list before the agent starts
  check.py write             PreToolUse hook on Edit and Write: denies code that breaks a rule before it is written
  check.py started           SubagentStart hook: gives every agent the rules
  check.py merge             PreToolUse hook: denies a "git merge" of a branch that breaks a rule
  check.py agent             SubagentStop hook: sends an agent back when its work breaks a rule
  check.py branch <name>     by hand: checks a branch
  check.py folder <path>     by hand: checks a worktree, with its uncommitted files

It reads the lines that the work adds to src/, and the feature list. It cannot judge everything: a clean result does not
replace reading the diff.
"""
import json
import os
import re
import shlex
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
IDRAK = "D:/Projects/Idrak"                              # read only
FEATURES = "docs/MASWADDA-AI-FEATURES.md"
RULES = ("CLAUDE.md", "tools/idrak-rules/")

AI_LIBRARY = (r"OnnxRuntime|Microsoft\.ML\b|Microsoft\.ML\.|TorchSharp|TensorFlow|LLama(Sharp)?\b|OpenAI|Anthropic|Ollama|SemanticKernel"
              r"|Microsoft\.Extensions\.AI|Whisper\.net|Tesseract|OpenCv|Emgu|Azure\.AI|Google\.Cloud\.\w*(AI|Vision|Speech)|HuggingFace"
              r"|Microsoft\.CognitiveServices|System\.Speech|Windows\.Media\.(Ocr|SpeechRecognition|SpeechSynthesis)|DirectML|OpenVino")
CHECKS = [
    ("another AI library", re.compile(r"(PackageReference\s+Include=\"|^\s*(global\s+)?using\s+(static\s+)?|DllImport\(\"|LibraryImport\(\")[^\"]*(" + AI_LIBRARY + ")", re.I), None),
    ("an online AI service", re.compile(r"api\.openai\.com|api\.anthropic\.com|generativelanguage\.googleapis|openai\.azure\.com|api-inference\.huggingface|router\.huggingface|openrouter\.ai|localhost:11434", re.I), None),
    ("a model download outside Idrak", re.compile(r"huggingface\.co/\S*(resolve|api/)|new HttpClient\b.*(model|weights)|\.(safetensors|gguf|onnx)\b.*(GetStreamAsync|GetByteArrayAsync|DownloadFile)", re.I), None),
    ("web calls in the Idrak adapter", re.compile(r"\bHttpClient\b"), re.compile(r"^src/Maswadda\.Ai\.Idrak/")),
    ("its own similarity maths", re.compile(r"\bTensorPrimitives\b|\b(static|private|public|internal)\b[^=;(]*\b\w*(CosineSimilarity|Cosine|DotProduct|EuclideanDistance)\s*\(", re.I), None),
    ("its own memory maths", re.compile(r"\b(static|private|public|internal)\b[^=;(]*\b\w*(Estimate\w*(Memory|Ram|Vram|Bytes)|BytesPer(Weight|Parameter|Token)|FitsIn(Memory|Vram|Gpu))\w*\s*\(", re.I), None),
    ("its own model or device chooser", re.compile(r"\b(class|record|struct)\s+\w*(Setup|Model|Device|Weights?)\w*(Planner|Recommender|Advisor|Chooser)\b"), None),
    ("a stand-in for a model", re.compile(r"\b(class|record|static|private|public|internal)\b[^=;(]*\b\w*(Heuristic|Clustering|KMeans|Silhouette|Jaccard|TfIdf|KeywordExtractor|KeywordClassifier)\w*\b"), None),
    ("Idrak used outside the adapter", re.compile(r"^\s*(global\s+)?using\s+(static\s+)?Idrak\b|PackageReference\s+Include=\"Idrak"), re.compile(r"^src/Maswadda\.(Domain|Application|Infrastructure)/")),
]


def git(*args, cwd=ROOT):
    done = subprocess.run(["git", "-C", cwd, *args], capture_output=True)
    if done.returncode != 0:
        raise RuntimeError("git " + " ".join(args) + ": " + done.stderr.decode("utf-8", "replace").strip())
    return done.stdout.decode("utf-8", "replace")


def added(diff):
    """(file, line) of every added line of a diff."""
    name = ""
    for line in diff.splitlines():
        if line.startswith("+++ "):
            name = line[6:] if line.startswith("+++ b/") else ""
        elif line.startswith("+") and name:
            yield name, line[1:]


def has_api(cell):
    return not re.match(r"(None|Not Idrak)", cell) and ("`" in cell or "Idrak" in cell)


def problems(lines, features, changed):
    found = []
    for name, line in lines:
        if not name.startswith("src/") or not name.endswith((".cs", ".csproj", ".props", ".targets", ".xaml")) or line.strip().startswith("//"):
            continue
        for what, pattern, where in CHECKS:
            if pattern.search(line) and (where is None or where.search(name)):
                found.append(f"{name}: adds {what}: {line.strip()[:140]}")
    if features is not None:
        inside = False
        for line in features.splitlines():
            if line.startswith("## "):
                inside = line.startswith("## Details:")
            cells = [c.strip() for c in line.split("|")]
            if inside and len(cells) > 4 and re.fullmatch(r"[A-Z]\d+", cells[1]):
                api = cells[3]
                if not has_api(api):
                    found.append(f"{FEATURES}: {cells[1]} names no Idrak API")
    rules = [c for c in changed if c.startswith(RULES)]
    return found, rules


def check_branch(ref):
    commit = git("rev-parse", "--verify", "--quiet", ref + "^{commit}").strip()
    base = git("merge-base", "main", commit).strip()
    diff = git("-c", "core.quotepath=off", "diff", "--no-color", "--no-ext-diff", base, commit)
    changed = git("diff", "--name-only", base, commit).splitlines()
    features = git("show", f"{commit}:{FEATURES}") if FEATURES in changed else None
    return problems(added(diff), features, changed)


def check_folder(folder):
    base = git("merge-base", "main", "HEAD", cwd=folder).strip()
    lines = list(added(git("-c", "core.quotepath=off", "diff", "--no-color", "--no-ext-diff", base, cwd=folder)))
    changed = git("diff", "--name-only", base, cwd=folder).splitlines()
    for name in git("ls-files", "--others", "--exclude-standard", cwd=folder).splitlines():
        changed.append(name)
        if name.startswith("src/") and name.endswith((".cs", ".csproj", ".xaml")):
            with open(os.path.join(folder, name), encoding="utf-8", errors="replace") as file:
                lines += [(name, line) for line in file.read().splitlines()]
    features = None
    if FEATURES in changed:
        with open(os.path.join(folder, FEATURES), encoding="utf-8") as file:
            features = file.read()
    return problems(lines, features, changed)


def merged(command):
    """The branches that a shell command merges."""
    refs = []
    for part in re.split(r"[;\n|&(){}]+", command):
        try:
            words = shlex.split(part, posix=True)
        except ValueError:
            words = part.split()
        while words and (re.fullmatch(r"\w+=.*", words[0]) or words[0] in ("if", "then", "do", "else", "time", "!")):
            words.pop(0)
        if not words or not re.fullmatch(r"(.*[\\/])?git(\.exe)?", words[0], re.I):
            continue
        i = 1
        while i < len(words) and words[i].startswith("-"):
            i += 2 if words[i] in ("-C", "-c", "--git-dir", "--work-tree") else 1
        if i >= len(words) or words[i] != "merge":
            continue
        rest = words[i + 1:]
        if any(w in ("--abort", "--continue", "--quit") for w in rest):
            continue
        skip = False
        for word in rest:
            if skip:
                skip = False
            elif word in ("-m", "-F", "-s", "-X", "--strategy", "--strategy-option", "--file", "--into-name", "--cleanup"):
                skip = True
            elif re.match(r"\d?>", word):
                break
            elif not word.startswith("-"):
                refs.append(word)
    return refs


def listing(found):
    more = f"\n- and {len(found) - 15} more" if len(found) > 15 else ""
    return "\n".join("- " + f for f in found[:15]) + more


def decide(decision, reason):
    print(json.dumps({"hookSpecificOutput": {"hookEventName": "PreToolUse", "permissionDecision": decision, "permissionDecisionReason": reason}}))


def merge_hook(data):
    refs = merged(str((data.get("tool_input") or {}).get("command") or ""))
    changed_rules = []
    for ref in refs:
        try:
            found, rules = check_branch(ref)
        except Exception as error:                      # not checked means not merged
            decide("deny", f"Idrak check: could not check \"{ref}\", so it is not merged. Write the branch name in full, without a variable. ({error})")
            return
        if found:
            decide("deny", f"Idrak check: \"{ref}\" breaks the rules in CLAUDE.md, so it is not merged. Fix or drop it, and tell the owner.\n{listing(found)}")
            return
        changed_rules += rules
    if changed_rules:
        decide("ask", "This merge changes the Idrak rules or their check: " + ", ".join(sorted(set(changed_rules))) + ". Allow it?")
    elif refs:
        print(json.dumps({"hookSpecificOutput": {"hookEventName": "PreToolUse", "additionalContext":
              "Idrak check: no rule break found in " + ", ".join(refs) + ". The check cannot see everything: CLAUDE.md also asks you to read the whole diff before merging, and to tell the owner the result."}}))


def agent_hook(data):
    if data.get("stop_hook_active"):
        return 0                                         # sent back once already; the merge check still holds
    folder = os.path.join(ROOT, ".claude", "worktrees", "agent-" + str(data.get("agent_id") or ""))
    if not os.path.isdir(folder):
        folder = data.get("cwd") or ROOT
        if os.path.normcase(os.path.abspath(folder)) == os.path.normcase(ROOT):
            return 0                                     # it worked in no worktree of its own
    try:
        found, _ = check_folder(folder)
    except Exception as error:
        print(f"Idrak check: your work could not be checked ({error}). Say so in your report.", file=sys.stderr)
        return 2
    if found:
        print("Idrak check: your work breaks the rules in CLAUDE.md. Take these parts out (do not hide or rename them), or, if a line is a "
              "false alarm, explain it in your report. Then repeat your full report.\n" + listing(found), file=sys.stderr)
        return 2
    return 0


def feature_list():
    """What the list says of each feature: {id: (name, done, on hold, Idrak API)}."""
    with open(os.path.join(ROOT, FEATURES), encoding="utf-8") as file:
        text = file.read()
    apis = {}
    for line in text[text.index("## Details:"):].splitlines():
        cells = [c.strip() for c in line.split("|")]
        if len(cells) > 4 and re.fullmatch(r"[A-Z]\d+", cells[1]):
            apis[cells[1]] = cells[3]
    known = {}
    for box, key, name, rest in re.findall(r"^[│ ]*[├└]── \[(.)\] ([A-Z]\d+) (.*?)  \[(.*)\]$", text, re.M):
        known[key] = (name, box == "x", "⏸" in rest, apis.get(key, ""))
    return known


def missing_in_idrak(names):
    """The names that Idrak does not declare at the commit Maswadda uses."""
    with open(os.path.join(ROOT, "src/Maswadda.Ai.Idrak/Maswadda.Ai.Idrak.csproj"), encoding="utf-8") as file:
        commit = re.search(r"<IdrakVersion[^>]*>[^<]*?\.([0-9a-f]{7,40})</IdrakVersion>", file.read())[1]
    missing = []
    for name in names:
        parts = [re.sub(r"\W.*", "", p) for p in name.split(".")]
        for part, declared in ((parts[0], r"(class|record|struct|interface|enum)\s+(struct\s+|class\s+)?" + parts[0] + r"\b" + (r"|\bstatic\b.*\s" + parts[0] + r"\s*[(<]" if len(parts) == 1 else "")), (parts[-1], r"\b" + parts[-1] + r"\b")):
            done = subprocess.run(["git", "-C", IDRAK, "grep", "-qP", declared, commit, "--", "src/*.cs"], capture_output=True)
            if done.returncode > 1:
                raise RuntimeError(done.stderr.decode("utf-8", "replace").strip())
            if done.returncode == 1:
                missing.append(f"{name}: Idrak has no {part} in the version Maswadda uses")
                break
    return missing


def plan_of(brief):
    """The steps under the line "Idrak steps:" and what is wrong with them."""
    start = re.search(r"^\W*Idrak steps:\W*$", brief, re.M | re.I)
    steps = []
    for line in brief[start.end():].splitlines()[1:] if start else []:
        if not re.match(r"\s*[-*] ", line):
            break
        steps.append(line.strip()[2:])
    wrong, names = [], []
    for step in steps:
        apis = re.findall(r"`([A-Z][\w.<>]*)", step)
        if apis:
            names += apis
        elif not step.startswith("Maswadda:"):
            wrong.append(f"the step \"{step[:100]}\" names no Idrak API")
    if not names:
        wrong.append("no step names an Idrak API")
    return steps, wrong + missing_in_idrak(dict.fromkeys(names))


def write_hook(data):
    call = data.get("tool_input") or {}
    where = re.search(r"(?:^|/)(src/Maswadda\..*)$", str(call.get("file_path") or "").replace("\\", "/"))
    if not where:
        return
    before = set(str(call.get("old_string") or "").splitlines())
    if "content" in call and os.path.isfile(call["file_path"]):
        with open(call["file_path"], encoding="utf-8", errors="replace") as file:
            before = set(file.read().splitlines())
    text = str(call.get("content") or call.get("new_string") or "")
    found, _ = problems([(where[1], line) for line in text.splitlines() if line not in before], None, [])
    if found:
        decide("deny", "Idrak check: this code is not written, because AI must come from Idrak. Use Idrak's API, or stop and report that Idrak "
               "lacks it. Do not rename it to pass.\n" + listing(found))


def start_hook(data):
    brief = str((data.get("tool_input") or {}).get("prompt") or "")
    line = re.search(r"^\W*AI features:\s*(.+?)\s*$", brief, re.M | re.I)
    if not line:
        decide("deny", "Idrak check: the brief does not say which AI features it is about. Check " + FEATURES + " first, then add a line to the brief: "
               "\"AI features: S2, W9\" with the IDs from the list, or \"AI features: none\" when the work builds and changes no AI.")
        return
    if re.fullmatch(r"none\W*", line[1], re.I):
        return
    ids = re.findall(r"\b[A-Z]\d+\b", line[1])
    try:
        known = feature_list()
    except Exception as error:
        decide("deny", f"Idrak check: could not read the feature list, so the agent does not start. ({error})")
        return
    wrong = [] if ids else ["the line names no feature ID and does not say \"none\""]
    for key in ids:
        if key not in known:
            wrong.append(f"{key} is not on the list, so Idrak does not do it, or it was removed")
        elif known[key][2]:
            wrong.append(f"{key} {known[key][0]} is on hold until the owner agrees")
        elif not has_api(known[key][3]):
            wrong.append(f"{key} {known[key][0]} names no Idrak API")
    if wrong:
        decide("deny", "Idrak check: the agent does not start. Tell the owner.\n" + listing(wrong))
        return
    try:
        steps, wrong = plan_of(brief)
    except Exception as error:
        steps, wrong = [], [f"the plan could not be checked in Idrak's source ({error})"]
    if wrong:
        decide("deny", "Idrak check: the agent does not start, because the plan is not all Idrak. Add a part to the brief:\nIdrak steps:\n"
               "- compare the cards: `VectorIndex.Search`\n- Maswadda: show the list\nEvery AI step names its Idrak API; \"Maswadda:\" is only for screens, "
               "saving and plain rules. If Idrak lacks a step, do not build the feature: tell the owner.\n" + listing(wrong))
        return
    new = [key for key in ids if not known[key][1]]
    if new:
        decide("ask", "Start an agent on AI features that are not finished? Idrak does them with:\n"
               + "\n".join(f"- {key} {known[key][0]}: {known[key][3].replace('`', '')}" for key in new)
               + "\nThe plan, checked in Idrak's source:\n" + "\n".join("- " + s.replace("`", "") for s in steps))


def started_hook(_):
    print(json.dumps({"hookSpecificOutput": {"hookEventName": "SubagentStart", "additionalContext":
          "Idrak rules of this project (CLAUDE.md has them in full; read it on main). Never implement AI without Idrak: running, downloading, "
          "choosing devices and weights, checking memory, embedding and comparing are all Idrak's. No other AI library, no online AI service, no "
          "model chooser or similarity or memory maths of your own, no fallback that looks like AI. If Idrak lacks a step, stop and report it: do "
          "not write a replacement. Work only on features that " + FEATURES + " lists and that are not on hold. Your work is checked when you "
          "finish and again before it is merged."}}))


def main():
    mode = sys.argv[1] if len(sys.argv) > 1 else ""
    if mode in ("branch", "folder"):
        sys.stdout.reconfigure(encoding="utf-8")
        found, rules = (check_branch if mode == "branch" else check_folder)(sys.argv[2])
        print(listing(found) if found else "No rule break found.")
        if rules:
            print("Changes the rules: " + ", ".join(rules))
        return 1 if found else 0
    data = json.loads(sys.stdin.buffer.read().decode("utf-8", "replace") or "{}")
    if mode in ("merge", "start", "write", "started"):
        {"merge": merge_hook, "start": start_hook, "write": write_hook, "started": started_hook}[mode](data)
        return 0
    return agent_hook(data) if mode == "agent" else 1


if __name__ == "__main__":
    sys.exit(main())
