"""Which words do people really write, and what are they built of? Makes assets/known.bin, with which the translator
notices words that do not exist. For each language: two letters, the number of bytes, and a Bloom filter over
  word            every word of the collections
  begin-          beginnings of several words (in Turkish every word can be one, so they are not listed)
  xx-ending       endings that follow five or more beginnings with these last two letters

python known.py FOLDER OUT.bin
FOLDER holds <language>-*.txt, one sentence per line. Used: Tatoeba (CC BY 2.0 FR), sentences of Common Voice (CC0).
"""
import collections, glob, os, re, sys

# Where the translator invented words in tests and where the collections are large enough to tell.
LANGUAGES = ['tr', 'ru', 'de', 'pl', 'es', 'it']
BITS, LOOKS = 16, 11


def small(text, language): return (text.replace('İ', 'i').replace('I', 'ı') if language == 'tr' else text).lower()


def places(key, size):
    h = 0xcbf29ce484222325
    for b in key.encode('utf-16-le'): h = (h ^ b) * 0x100000001b3 & 0xffffffffffffffff
    first, step = h & 0xffffffff, h >> 32 | 1
    return [(first + i * step) % size for i in range(LOOKS)]


def keys(words, language):
    begins = collections.Counter(w[:i] for w in words for i in range(max(3, len(w) - 5), len(w) + 1))
    begins = words if language == 'tr' else {b for b, n in begins.items() if n > 1}
    endings = collections.Counter(w[i - 2:i] + '-' + w[i:] for w in words for i in range(max(2, len(w) - 12), len(w)) if w[:i] in begins)
    return list(words) + ([] if language == 'tr' else [b + '-' for b in begins]) + [e for e, n in endings.items() if n >= 5]


if __name__ == '__main__':
    folder, out = sys.argv[1], sys.argv[2]
    with open(out, 'wb') as f:
        for language in LANGUAGES:
            words = set()
            for name in glob.glob(os.path.join(folder, language + '-*.txt')):
                for line in open(name, encoding='utf8', errors='replace'): words.update(re.findall(r'[^\W\d_]+', small(line, language)))
            every = keys(words, language)
            bits = bytearray(len(every) * BITS // 8 + 1)
            for k in every:
                for p in places(k, len(bits) * 8): bits[p >> 3] |= 1 << (p & 7)
            f.write(language.encode() + len(bits).to_bytes(4, 'little') + bits)
            print(language, len(words), 'words,', len(every), 'keys,', len(bits) >> 10, 'KB', flush=True)
