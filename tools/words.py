"""Which of the translator's 128 219 word pieces does each language need? Makes assets/words.bin: two bytes per piece,
one bit per language in the order of LANGUAGES. A choice among a few thousand pieces is much faster than among all.

python words.py TOKENIZER.json FOLDER OUT.bin
FOLDER holds <language>-*.txt, one sentence per line: everyday sentences (all their pieces count) and *wiki*, *europarl*,
*setimes* (pieces that occur three times or more count). Used: Tatoeba (CC BY 2.0 FR), sentences of Common Voice (CC0).
"""
import collections, glob, os, sys, unicodedata
from tokenizers import Tokenizer

LANGUAGES = ['en', 'tr', 'de', 'fr', 'es', 'pt', 'ru', 'uk', 'it', 'pl', 'zh', 'ja', 'ko']
SIZE, END, COMMON = 128219, 1, 5000
CYRILLIC = {'ru': set('абвгдеёжзийклмнопрстуфхцчшщъыьэюя'), 'uk': set("абвгґдеєжзиіїйклмнопрстуфхцчшщьюя'")}
SCRIPTS = {'zh': {'CJK'}, 'ja': {'CJK', 'HIRAGANA', 'KATAKANA', 'KATAKANA-HIRAGANA', 'IDEOGRAPHIC'}, 'ko': {'HANGUL'}}

tokenizer, folder, out = Tokenizer.from_file(sys.argv[1]), sys.argv[2], sys.argv[3]
text = {i: t.replace('▁', '') for t, i in tokenizer.get_vocab().items() if i < SIZE}
special = {i for i, t in tokenizer.get_added_tokens_decoder().items() if t.special}


def count(language):
    talk, wide = collections.Counter(), collections.Counter()
    for f in glob.glob(os.path.join(folder, language + '-*.txt')):
        lines = [x.strip() for x in open(f, encoding='utf8', errors='replace')]
        c = wide if any(w in os.path.basename(f) for w in ('wiki', 'europarl', 'setimes')) else talk
        for i in range(0, len(lines), 20000):
            for e in tokenizer.encode_batch(lines[i:i + 20000], add_special_tokens=False): c.update(e.ids)
    return talk, wide


def letters(t): return {c for c in t if c.isalpha()}
def script(c): return unicodedata.name(c, '?').split()[0]


everywhere = {END} | {i for i, t in text.items() if i not in special and (not letters(t) or t.startswith('<0x') or t.isascii() and len(t) <= 2)}
masks = [0] * SIZE
for bit, language in enumerate(LANGUAGES):
    talk, wide = count(language)
    if language == 'en': everywhere |= {i for i, _ in talk.most_common(COMMON)}
    use = everywhere | set(talk) | {i for i, n in wide.items() if n >= 3}
    if language in CYRILLIC: use |= {i for i, t in text.items() if letters(t) and {c.lower() for c in letters(t)} <= CYRILLIC[language]}
    if language in SCRIPTS: use |= {i for i, t in text.items() if letters(t) and {script(c) for c in letters(t)} <= SCRIPTS[language]}
    use = {i for i in use if i < SIZE and (i == END or i not in special)}
    for i in use: masks[i] |= 1 << bit
    print(language, len(use), flush=True)
open(out, 'wb').write(b''.join(m.to_bytes(2, 'little') for m in masks))
