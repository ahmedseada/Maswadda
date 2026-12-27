"""The proposed functions beside the nine of the pad agent (writes new-tools.json). None of them is built in the app yet."""
import json
S = lambda d: {"type": "string", "description": d}
E = lambda *v: {"type": "string", "enum": list(v)}
IDS = {"type": "array", "items": {"type": "string"}, "description": "card ids"}
def tool(tool, text, required=(), /, **p): return {"name": tool, "description": text, "parameters": {"type": "object", "properties": p, "required": list(required)}}
WHEN = S("the date and time in the user's own words")
TOOLS = [
 tool("write_text", "Hand a writing job to the writer: a mail, message, article, script, plan, invitation. Never write such a text yourself.", ["request"],
      request=S("what to write, in the user's words"), cards={**IDS, "description": "ids of cards the text is about"}),
 tool("ai_card", "Translate, summarize or explain one card.", ["card", "action"], card=S("card id"), action=E("translate", "summarize", "explain"), language=E("arabic", "english")),
 tool("search_pads", "Search all pads of the user, not only this one.", ["query"], query=S("words to search")),
 tool("create_pad", "Create a new pad.", ["name"], name=S("pad name")),
 tool("open_pad", "Open another pad.", ["name"], name=S("pad name")),
 tool("rename_pad", "Give this pad a new name.", ["name"], name=S("new name")),
 tool("add_timer", "Start a countdown.", ["minutes"], minutes={"type": "number"}),
 tool("add_reminder", "Remind the user of something at a time.", ["text", "when"], text=S("what to remember"), when=WHEN, repeat=E("daily", "weekdays", "weekly", "monthly")),
 tool("add_event", "Put an appointment in the calendar.", ["title", "when"], title=S("event title"), when=WHEN),
 tool("fold_cards", "Fold cards to their title, or unfold them.", ["cards", "folded"], cards=IDS, folded={"type": "boolean"}),
 tool("set_theme", "Change the look of the app.", ["theme"], theme=E("light", "dark", "dracula")),
 tool("export_pad", "Save a picture of this pad as a PNG file."),
]
if __name__ == "__main__":
    json.dump(TOOLS, open("new-tools.json", "w", encoding="utf-8", newline="\n"), indent=1, ensure_ascii=False); print(len(TOOLS))
