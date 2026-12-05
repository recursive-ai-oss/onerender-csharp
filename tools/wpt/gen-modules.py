#!/usr/bin/env python3
"""Regenerates tools/wpt/modules.json from a WPT checkout.

The thirty original modules (set "core") keep their ids and directories so old numbers stay comparable. Every other directory under
css/ that holds a file linking a reference gets a module of its own (set "css"): css/<dir> becomes <dir> (lower case), and a
directory of css/CSS2 that no core module covers becomes css2-<dir>. Files directly inside css/CSS2/ go to "css2-root" (a
directory written "<dir>/." means its own files only). Usage: gen-modules.py <wpt checkout> [modules.json]
"""
import json, os, re, sys

wpt = sys.argv[1]
path = sys.argv[2] if len(sys.argv) > 2 else os.path.join(os.path.dirname(os.path.abspath(__file__)), "modules.json")
old = json.load(open(path))["modules"]
core = [m for m in old if m.get("set", "core") == "core"]
covered = {d for m in core for d in m["dirs"]}
link = re.compile(r"<link\b[^>]*\brel\s*=\s*[\"']?(?:mis)?match\b", re.I)
exts = (".html", ".htm", ".xht", ".xhtml", ".svg")
skip = {"resources", "support", "tools", "reference", "references", "reftest-references"}

def has_reftest(d, recurse=True):
    for root, dirs, files in os.walk(d):
        dirs[:] = [x for x in dirs if x not in skip] if recurse else []
        for f in files:
            if f.endswith(exts):
                with open(os.path.join(root, f), encoding="utf-8", errors="replace") as h:
                    if link.search(h.read()):
                        return True
    return False

extra = []
cssdir = os.path.join(wpt, "css")
for name in sorted(os.listdir(cssdir)):
    d = os.path.join(cssdir, name)
    if not os.path.isdir(d) or name in skip or name == "common":
        continue
    rel = "css/" + name
    if name == "CSS2":
        for sub in sorted(os.listdir(d)):
            sd = os.path.join(d, sub)
            r2 = rel + "/" + sub
            if os.path.isdir(sd) and sub not in skip and sub != "archive" and r2 not in covered and has_reftest(sd):
                extra.append({"id": "css2-" + sub.lower(), "set": "css", "dirs": [r2]})
        if has_reftest(d, recurse=False):
            extra.append({"id": "css2-root", "set": "css", "dirs": [rel + "/."]})
        continue
    if rel not in covered and has_reftest(d):
        extra.append({"id": name.lower(), "set": "css", "dirs": [rel]})

for m in core:
    m["set"] = "core"
ids = [m["id"] for m in core + extra]
assert len(ids) == len(set(ids)), "duplicate module id"
out = {"modules": core + extra}
with open(path, "w") as f:
    f.write("{\n  \"modules\": [\n")
    f.write(",\n".join("    " + json.dumps(m) for m in out["modules"]))
    f.write("\n  ]\n}\n")
print(len(core), "core,", len(extra), "more")
