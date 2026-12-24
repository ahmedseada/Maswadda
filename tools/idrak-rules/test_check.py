"""Tests of check.py: python tools/idrak-rules/test_check.py"""
import contextlib
import io
import json
import unittest

import check


PLAN = "**AI features: X**\nBuild it.\n\nIdrak steps:\n- write the text: `ChatGenerator.StreamAsync`\n- compare: `VectorIndex.Search`\n- Maswadda: show it\n"


def run(hook, tool_input):
    out = io.StringIO()
    with contextlib.redirect_stdout(out):
        hook({"tool_input": tool_input})
    return json.loads(out.getvalue())["hookSpecificOutput"] if out.getvalue() else {}


def breaks(line, name="src/Maswadda.App/X.cs"):
    return bool(check.problems([(name, line)], None, [])[0])


class Rules(unittest.TestCase):
    def test_breaks(self):
        for line in ['using Microsoft.ML.OnnxRuntime;', 'using OpenAI.Chat;', 'using Windows.Media.Ocr;', 'var u = "https://api.openai.com/v1";',
                     'public static class BestSetupPlanner', 'internal sealed class ModelRecommender', 'private static double CosineSimilarity(float[] a, float[] b)',
                     'public static long EstimateMemory(long parameters)', 'float x = TensorPrimitives.CosineSimilarity(a, b);']:
            self.assertTrue(breaks(line), line)
        self.assertTrue(breaks('<PackageReference Include="LLamaSharp" Version="1" />', "src/Maswadda.App/M.csproj"))
        self.assertTrue(breaks("using Idrak.Text;", "src/Maswadda.Application/X.cs"))
        self.assertTrue(breaks("var http = new HttpClient();", "src/Maswadda.Ai.Idrak/X.cs"))

    def test_allowed(self):
        for line in ['using Maswadda.Application;', 'using System.IO;', '// like OpenAI', 'var index = new VectorIndex(size, VectorMetric.Cosine);', 'public sealed class ModelPickerViewModel']:
            self.assertFalse(breaks(line), line)
        self.assertFalse(breaks("using Idrak.Text;", "src/Maswadda.Ai.Idrak/X.cs"))
        self.assertFalse(breaks("using OpenAI;", "docs/x.md"))

    def test_list_needs_an_api(self):
        text = "## Details: x\n| N3 | menu | Not Idrak: it opens | – |\n| W1 | menu | `ChatGenerator` | – |\n"
        self.assertEqual(1, len(check.problems([], text, [])[0]))


class Merges(unittest.TestCase):
    def test_finds_branches(self):
        for command, refs in {
            "git merge a": ["a"], "cd x && git -C D:/y merge --ff-only a | tail -1": ["a"], 'git merge -m "a b" x': ["x"], "git status; git merge --no-ff b 2>&1": ["b"],
            "git merge --abort": [], "git merge-base main a": [], "git log --merges": [], 'echo "git merge a"': [], "if ($?) { git merge c }": ["c"], "git -c a=b merge $B": ["$B"],
        }.items():
            self.assertEqual(refs, check.merged(command), command)

    def test_unknown_branch_is_denied(self):
        self.assertEqual("deny", run(check.merge_hook, {"command": "git merge $B"})["permissionDecision"])

    def test_other_commands_pass(self):
        self.assertEqual({}, run(check.merge_hook, {"command": "git status"}))


class Writes(unittest.TestCase):
    def test_writes(self):
        path = "D:\\x\\.claude\\worktrees\\agent-1\\src\\Maswadda.App\\Nope.cs"
        bad = "public static class BestSetupPlanner"
        self.assertEqual("deny", run(check.write_hook, {"file_path": path, "content": bad})["permissionDecision"])
        self.assertEqual("deny", run(check.write_hook, {"file_path": path, "old_string": "a", "new_string": bad})["permissionDecision"])
        self.assertEqual({}, run(check.write_hook, {"file_path": path, "old_string": bad, "new_string": bad + "\nint x;"}))
        self.assertEqual({}, run(check.write_hook, {"file_path": "D:\\x\\docs\\a.md", "content": bad}))


class Starts(unittest.TestCase):
    def decision(self, prompt):
        return run(check.start_hook, {"prompt": prompt}).get("permissionDecision")

    def test_starts(self):
        for prompt, decision in {"Build something": "deny", "AI features: none\nFix a menu": None, "AI features: M7": "deny", "AI features: I11": "deny",
                                 "AI features: later": "deny", PLAN.replace("X", "R4, O11"): "ask", PLAN.replace("X", "W1"): None,
                                 "AI features: W1": "deny", "AI features: W1, I8": "deny", PLAN.replace("X", "W1") + "- group the cards: our own rules\n": "deny",
                                 PLAN.replace("X", "W1") + "- group the cards: `CardClusterer.Group`\n": "deny", PLAN.replace("X", "W1") + "- find: `VectorIndex.GroupByTopic`\n": "deny"}.items():
            self.assertEqual(decision, self.decision(prompt), prompt)


if __name__ == "__main__":
    unittest.main()
