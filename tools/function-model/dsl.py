"""The small language the exam, the tuning set and the training examples are written in: pads of cards, requests and the calls expected."""
import json

# A value of a key: a plain value must be the same; has(...) needs these words ("a|b": one of them); one(...) is one of a few values.
def has(*words): return {"has": list(words)}
def one(*values): return {"one": list(values)}
def call(tool, /, **args): return {"name": tool, "args": {k: v for k, v in args.items() if v is not None}}

def add(type, *words): return call("add_card", type=type, all=has(*words))   # "all": the title and the text together
def edit(card, title=None, text=None): return call("edit_card", card=card, title=title, text=text)
def delete(card): return call("delete_card", card=card)
def move(cards, direction): return call("move_cards", cards=cards.split(), direction=direction)
def arrange(cards, layout): return call("arrange_cards", cards=cards.split(), layout=layout)
def color(cards, color): return call("color_cards", cards=cards.split(), color=color)
def connect(a, b): return call("connect_cards", **{"from": a, "to": b})
def task(card, words, done=True): return call("set_task", card=card, task=words, done=done)
def fold(cards, folded=True): return call("fold_cards", cards=cards.split(), folded=folded)
def pad(name): return call("create_pad", name=name)
def open_(name): return call("open_pad", name=name)
def rename(name): return call("rename_pad", name=name)
def search(*words): return call("search_pads", query=has(*words))
def timer(minutes): return call("add_timer", minutes=minutes)
def remind(when, *words, repeat=None): return call("add_reminder", text=has(*words), when=when, repeat=repeat)
def event(when, *words): return call("add_event", title=has(*words), when=when)
def theme(name): return call("set_theme", theme=name)
def export(): return call("export_pad")
def ai(card, action, language=None): return call("ai_card", card=card, action=action, language=language)
def write(*words, cards=None): return call("write_text", request=has(*words), cards=cards.split() if cards else None)

class Requests:
    def __init__(self): self.pads, self.rows, self.pad = {}, [], None
    def on(self, name, *cards):
        """Starts a pad: (type, title, text) for c1, c2 and so on."""
        self.pads[name] = [dict(id=f"c{i + 1}", type=t, title=h, text=x) for i, (t, h, x) in enumerate(cards)]
        self.pad = name
    def ask(self, kind, text, *calls, at="", says=None, alt=None):
        """One request: at = the mentioned cards, says = words the answer needs, alt = another list of calls that is as good."""
        self.rows.append(dict(id=len(self.rows) + 1, kind=kind, pad=self.pad, mentions=at.split(), request=text,
                              keys=[list(calls)] + ([alt] if alt is not None else []), says=says or []))
    def save(self, path):
        with open(path, "w", encoding="utf-8", newline="\n") as f:
            for r in self.rows: f.write(json.dumps({**r, "cards": self.pads[r["pad"]]}, ensure_ascii=False) + "\n")
        arabic = sum(any("\u0600" <= c <= "\u06ff" for c in r["request"]) for r in self.rows)
        print(path, len(self.rows), "requests,", arabic, "Arabic")
