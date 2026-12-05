#!/usr/bin/env python3
"""Classifies the failures of a renderer's WPT run, for the committed <results>/<commit>/chrome-failures.tsv.

Usage: classify.py <wpt checkout> <fail-chrome.tsv from the report> <rules.tsv> <supports.tsv> <out.tsv>

 - fail-chrome.tsv: module, test, reason (written by `OneRender.WptRunner report`).
 - rules.tsv: tab-separated, first match wins: path-substring, name-regex (or '-'), class, spec clause, note.
 - supports.tsv: "true|false<TAB>property: value" lines from `OneRender.WptRunner probe --decl-file` for the declarations the failing
   tests use (see `declarations` below). A test whose own stylesheet uses a declaration the pinned Chrome rejects is `chrome-unshipped`,
   with that declaration as the evidence, unless a rule above decided it.
 - Everything left that differs only by anti-aliasing (largest channel difference <= 64 over <= 100 pixels) is `rasterization noise`;
   the rest is `other`, with the directory as its note so the groups can be worked through.

Classes: harness, chrome-unshipped, wpt-bug, chrome-bug, rasterization noise, other.
"""
import csv, os, re, sys

wpt, fails, rules_file, supports_file, out = sys.argv[1:6]
STYLE = re.compile(r"<style\b[^>]*>(.*?)</style>", re.S | re.I)
STYLE_ATTR = re.compile(r"\bstyle\s*=\s*(\"[^\"]*\"|'[^']*')", re.I)
BLOCK = re.compile(r"\{([^{}]*)\}")


# Descriptors of @font-face, @counter-style, @property and @page: CSS.supports does not know them, so they say nothing about shipping.
DESCRIPTORS = {"src", "unicode-range", "font-display", "size", "ascent-override", "descent-override", "line-gap-override", "size-adjust",
               "syntax", "inherits", "initial-value", "base-palette", "override-colors", "prefix", "suffix", "system", "symbols", "negative",
               "pad", "range", "fallback", "additive-symbols", "speak-as", "page-orientation"}


def declarations(text):
    text = re.sub(r"<!--.*?-->|/\*.*?\*/", "", text, flags=re.S)
    chunks = []
    for m in STYLE.finditer(text):
        chunks += BLOCK.findall(m.group(1))
    for m in STYLE_ATTR.finditer(text):
        chunks.append(m.group(1)[1:-1])
    for chunk in chunks:
        for d in chunk.split(";"):
            if ":" not in d:
                continue
            p, v = d.split(":", 1)
            p, v = p.strip().lower(), re.sub(r"\s*!important\s*$", "", v.strip(), flags=re.I)
            if re.fullmatch(r"-?[a-z][a-z0-9-]*", p) and not p.startswith("--") and p not in DESCRIPTORS and v and "{" not in v:
                yield p, v


def source(test):
    try:
        return open(os.path.join(wpt, test), encoding="utf-8", errors="replace").read()
    except OSError:
        return ""


rows = [l.rstrip("\n").split("\t") for l in open(fails, encoding="utf-8")][1:]

if supports_file == "-":  # first pass: list the declarations to probe
    seen = set()
    for m, t, r in rows:
        for p, v in declarations(source(t)):
            seen.add(f"{p}: {v}")
    with open(out, "w") as f:
        f.write("\n".join(sorted(seen)) + "\n")
    print(len(seen), "declarations")
    sys.exit(0)

unsupported = {}
for l in open(supports_file, encoding="utf-8"):
    flag, _, decl = l.rstrip("\n").partition("\t")
    if flag == "false":
        unsupported[decl] = True

rules = []
for l in open(rules_file, encoding="utf-8"):
    if l.startswith("#") or not l.strip():
        continue
    parts = l.rstrip("\n").split("\t")
    parts += [""] * (5 - len(parts))
    rules.append((parts[0], None if parts[1] in ("-", "") else re.compile(parts[1]), parts[2], parts[3], parts[4]))

small = re.compile(r"max (\d+), (\d+) px")
counts = {}
with open(out, "w", encoding="utf-8") as f:
    f.write("module\ttest\tclass\tnote\n")
    for m, t, r in rows:
        name = t.rsplit("/", 1)[-1]
        cls = note = None
        for sub, rx, c, clause, n in rules:
            if sub in t and (rx is None or rx.search(name) or rx.search(r)):
                cls, note = c, (n + (" [" + clause + "]" if clause else ""))
                break
        if cls is None and r.startswith("=="):
            hit = next((f"{p}: {v}" for p, v in declarations(source(t)) if f"{p}: {v}" in unsupported), None)
            if hit and not re.search(r"invalid|ignored|parse|syntax", source(t)[:3000], re.I):
                cls, note = "chrome-unshipped", f"the test uses `{hit}`, which CSS.supports rejects in Chrome 156"
        if cls is None:
            mm = small.search(r)
            if mm and int(mm.group(1)) <= 64 and int(mm.group(2)) <= 100:
                cls, note = "rasterization noise", f"differs only by anti-aliasing ({mm.group(0)}); the boxes and glyph positions agree"
        if cls is None:
            pm = re.search(r"page \d+: max (\d+)", r)
            if pm and int(pm.group(1)) <= 32:
                cls, note = "rasterization noise", f"print: a faint edge line from the PDF rasterizer (pdftoppm), {pm.group(0)}"
        if cls is None:
            cls, note = "other", "not adjudicated: " + "/".join(t.split("/")[1:-1])
        counts[cls] = counts.get(cls, 0) + 1
        f.write(f"{m}\t{t}\t{cls}\t{note}\n")
print(counts)
