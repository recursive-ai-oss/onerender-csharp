#!/usr/bin/env python3
"""Converts hyph-utf8 TeX pattern files into the plain text the engine embeds (src/OneRender/Text/Hyphenation/<lang>.txt).

Usage: gen_hyphenation.py <dir with <lang>.tex files (hyph-<lang>.tex of the collection, renamed)> <out dir>
Source: https://github.com/hyphenation/tex-hyphen, commit 5684c0f51c0b81133db2efbe60a408b4155a3ff5 (hyph-utf8/tex/generic/hyph-utf8/patterns/tex).
Output format: a line "<left> <right>" (fewest letters before and after a hyphen), the patterns (lower case, one per line, digits between letters,
'.' marking a word edge), an empty line, then the exceptions with their hyphens.
"""
import os, re, sys

# language tag -> (source file, fewest letters before, after). Only languages whose pattern file is under MIT, BSD, Unlicense or a similar
# permission are listed; see THIRD-PARTY-NOTICES.md. The two minimums are measured: with them the break points match a browser's
# for a list of test words in each language.
LANGS = {
    'af': ('af', 1, 2), 'be': ('be', 2, 2), 'bg': ('bg', 2, 2), 'cy': ('cy', 2, 3), 'da': ('da', 2, 2), 'de': ('de-1996', 2, 3),
    'en-gb': ('en-gb', 2, 3), 'es': ('es', 2, 3), 'et': ('et', 2, 3), 'fr': ('fr', 2, 3), 'gl': ('gl', 2, 2), 
    'it': ('it', 2, 4), 'ka': ('ka', 1, 2), 'la': ('la', 2, 2), 'lt': ('lt', 2, 2), 'nl': ('nl', 2, 2), 'pl': ('pl', 2, 2),
    'pt': ('pt', 2, 3), 'sk': ('sk', 2, 3), 'sl': ('sl', 2, 2), 'sq': ('sq', 2, 2), 'tk': ('tk', 2, 2), 'uk': ('uk', 2, 3),
}

def block(text, name):
    m = re.search(r'\\' + name + r'\s*\{', text)
    if not m:
        return ''
    i = m.end(); depth = 1; j = i
    while depth:
        c = text[j]
        depth += (c == '{') - (c == '}')
        j += 1
    return text[i:j - 1]

def main():
    src, out = sys.argv[1], sys.argv[2]
    os.makedirs(out, exist_ok=True)
    for tag, (name, left, right) in sorted(LANGS.items()):
        raw = open(os.path.join(src, '%s.tex' % name), encoding='utf-8').read()
        text = re.sub(r'(?<!\\)%.*', '', raw)
        pats = block(text, 'patterns').split()
        exc = block(text, 'hyphenation').split()
        with open(os.path.join(out, tag + '.txt'), 'w', encoding='utf-8', newline='\n') as f:
            f.write('%d %d\n' % (left, right))
            for p in pats:
                f.write(p.lower() + '\n')
            f.write('\n')
            for w in exc:
                f.write(w.lower() + '\n')
        print(tag, len(pats), 'patterns', len(exc), 'exceptions')

main()
