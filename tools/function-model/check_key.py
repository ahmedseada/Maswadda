"""Writes the log a perfect model would leave, to test the scorer and the key: it must score all of them right."""
import json, sys
def fill(v):
    return " ".join(w.split("|")[0] for w in v["has"]) if isinstance(v, dict) and "has" in v else v["one"][0] if isinstance(v, dict) else v
with open(sys.argv[2], "w", encoding="utf-8") as f:
    for l in open(sys.argv[1], encoding="utf-8"):
        r = json.loads(l); calls = []
        for c in r["keys"][-1]:
            a = {k: fill(v) for k, v in c["args"].items()}
            if "all" in a: a["title"] = "x"; a["text"] = a.pop("all")
            calls.append(dict(name=c["name"], args=a, error=None))
        f.write(json.dumps(dict(id=r["id"], calls=calls, answer="Done. " + " ".join(w.split("|")[0] for w in r["says"]), problem=None, seconds=1), ensure_ascii=False) + "\n")
