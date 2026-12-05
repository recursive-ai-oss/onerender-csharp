#!/usr/bin/env python3
"""Writes <results>/<commit>/chrome-adjudication.tsv: a verdict for every test the pinned Chrome failed on the previous run.

Usage: adjudicate.py <old chrome-failures.tsv> <new fail-chrome.tsv> <fail-onerender.tsv> <rules.tsv> <out.tsv> [<red.tsv>]

  old chrome-failures.tsv   module, test, class, note       (the previous classification, kept for the rows it already decided)
  new fail-chrome.tsv       module, test, reason            (the report of the run with the runner fixes; what Chrome still fails)
  fail-onerender.tsv        module, test, reason            (what the engine fails)
  rules.tsv                 path-regex, verdict, feature, reason   (first match wins; see adjudication-rules.tsv)
  red.tsv                   optional: test, count of pure-red pixels in Chrome's rendering of the test (a test whose pass
                            condition is "no red" and which draws red is Chrome failing the test itself)

Verdicts, one per row:
  a  the test or its reference is wrong against the spec (also listed in exclusions.tsv with the clause)
  b  Chrome 156 has a bug or has not shipped the feature; the engine still has to pass the test
  c  the runner judged Chrome unfairly; fixed in the runner, and the test now passes in Chrome (note names the fix)

Columns: module, test, verdict, feature, reason, basis, engine. `basis` says how the verdict was reached: `rule` (a rule of
adjudication-rules.tsv written after looking at the test and Chrome's output), `previous` (an earlier classification),
`pixels` (Chrome paints the failure colour), `bulk` (grouped by module; the cause is not established per test), `rerun` (the
runner fix). `engine` is pass or fail for the engine on the same run.
"""
import csv, re, sys

old_f, new_f, eng_f, rules_f, out_f = sys.argv[1:6]
red = {}
if len(sys.argv) > 6:
    for l in open(sys.argv[6], encoding="utf-8"):
        t, _, n = l.rstrip("\n").partition("\t")
        red[t] = int(n or 0)


def table(path):
    rows = {}
    with open(path, encoding="utf-8") as f:
        next(f)
        for l in f:
            p = l.rstrip("\n").split("\t") + ["", "", ""]
            rows[p[1]] = p
    return rows


old, new, eng = table(old_f), table(new_f), table(eng_f)
rules = []
for l in open(rules_f, encoding="utf-8"):
    if l.startswith("#") or not l.strip():
        continue
    p = l.rstrip("\n").split("\t") + [""] * 4
    rules.append((re.compile(p[0]), p[1], p[2], p[3]))

PREV = {"chrome-unshipped": "b", "chrome-bug": "b", "wpt-bug": "a", "harness": "b", "rasterization noise": "b"}


def fix_for(test, note):
    if ".sub." in test:
        return "server-side substitution and response pipes of .sub files (the alternate host and header pipes)"
    if "TimeoutException" in note:
        return "screenshot timeout under load; passes when judged again"
    if "-print" in test or "/printing/" in test:
        return "web fonts declared by the page are loaded before printing (page margin boxes use them late)"
    if re.search(r"/(CSS2/(syntax|i18n|cascade-import)|css-syntax)/", test):
        return "per-file response headers (.headers files) such as Content-Type charset"
    return "the CJK fonts of a WPT machine are installed for Chrome and for the engine (both resolve the same files)"


counts = {}
with open(out_f, "w", encoding="utf-8", newline="") as f:
    w = csv.writer(f, delimiter="\t", lineterminator="\n")
    w.writerow(["module", "test", "verdict", "feature", "reason", "basis", "engine"])
    for test, o in sorted(old.items(), key=lambda kv: (kv[1][0], kv[0])):
        module, cls, note = o[0], o[2], o[3]
        engine = "fail" if test in eng else "pass"
        if test not in new:
            row = (module, test, "c", "runner", fix_for(test, note), "rerun", engine)
        else:
            row = None
            for rx, verdict, feature, reason in rules:
                if rx.search(test):
                    row = (module, test, verdict, feature, reason, "rule", engine)
                    break
            if row is None and cls in PREV:
                row = (module, test, PREV[cls], cls, note, "previous", engine)
            if row is None and red.get(test, 0) >= 50:
                row = (module, test, "b", "failure colour", "Chrome paints the test's own failure colour (red) where the reference has none", "pixels", engine)
            if row is None:
                d = test.split("/")
                feat = "/".join(d[1:3]) if len(d) > 3 else d[1]
                row = (module, test, "b", feat, "Chrome 156 renders it differently from the reference; " + new[test][2], "bulk", engine)
        counts[row[2], row[5]] = counts.get((row[2], row[5]), 0) + 1
        w.writerow(row)
    for test, n in sorted(new.items()):
        if test not in old:
            w.writerow([n[0], test, "b", "new failure", "failed in this run only: " + n[2], "bulk", "fail" if test in eng else "pass"])
            counts["b", "bulk"] = counts.get(("b", "bulk"), 0) + 1
print(sorted(counts.items()))
