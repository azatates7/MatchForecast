#!/usr/bin/env python3
"""
Yorum satır düzeni (Coding standards.md "Yorum satırları"):
  1. <summary> / <remarks> etiketleri kendi satırında: "/// <summary>Metin</summary>" üç satıra, "/// <summary>Metin" ve
     "/// Metin</summary>" iki satıra ayrılır.
  2. Cümlenin devamı aynı satırda: ///, /* * */ ve art arda gelen // yorumlarında alt satıra kaymış devam satırı bir üst
     satırın sonuna eklenir. Üst satır nokta, soru, ünlem ya da noktalı virgülle bitmiyorsa devam satırıdır:
       - küçük harf, rakam ya da "(" ile başlıyorsa veya
       - büyük harfle başlıyor ve üst satır uzunsa (>= 50 karakter; kısa satır başlık olabilir).
     Üst satır iki noktayla bitiyorsa yalnızca küçük harfli düz bir kelimeyle başlayan satır devamdır.
     Birleştirilmez: madde başı ("- ", "* ", "1.", "•"), etiket (<param> vb.), @ ile başlayan JSDoc etiketi, kod gibi duran
     satır ({ } [ ] ` | # = ile başlar ya da ; { } ile biter), hizalanmış sütun (üç boşluk), "İçerik:" gibi başlık, boş
     satır; ayraç ("----") ya da dosya adıyla (".ts") biten satırdan sonraki satır.
Yalnızca yorum satırlarına dokunur; kod satırları aynen kalır. C# ham metni ("\"\"\"") atlanır. Migrations, bin, obj,
node_modules, dist atlanır.
Kapsam: backend (.cs) ve frontend / frontend-angular src (.ts, .tsx, .css). Paylaşılan React <-> Angular dosyalarında
aynı girdi aynı çıktıyı verir; eşitlik bozulmaz.
Kullanım: python3 scripts/comment-layout.py                       denetler, kurala uymayanları listeler ve 1 ile çıkar
          python3 scripts/comment-layout.py --apply               hepsini düzeltir
          python3 scripts/comment-layout.py --apply Dosya.cs ...  yalnızca verilen dosyaları düzeltir
          COMMENT_LAYOUT_DEBUG=1 ile her birleştirme stderr'e yazılır (gözden geçirmek için)
"""
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SKIPDIR = {'bin', 'obj', 'Migrations', 'node_modules', 'dist', '.git', '.angular'}
SCOPES = [('backend', ('.cs',)), ('frontend/src', ('.ts', '.tsx', '.css')), ('frontend-angular/src', ('.ts', '.css'))]
LOWER = 'abcçdefgğhıijklmnoöprsştuüvyzqwx'
LIST_ITEM = re.compile(r'^([-*•]|\d+[.)])\s')
TAG = re.compile(r'^(\s*///\s*)<(summary|remarks)>(.*)$')
CLOSE = re.compile(r'^(\s*///\s*)(.*)</(summary|remarks)>\s*$')
LONG_LINE = 50


def is_continuation(prev, cur):
    """prev / cur: iki ardışık yorum satırının metni (işaretsiz). cur, prev'in devamı mı ?"""
    if not prev or not cur:
        return False
    # Nokta, soru, ünlem ile biten satırdan sonra yeni cümle başlar (her cümle kendi satırında kalabilir).
    if prev[-1] in '.!?;{}' or prev.startswith('<'):
        return False
    # İki noktadan sonra yalnızca küçük harfli düz kelimeyle süren cümle birleşir ("yazılmaz: misafir sınırları ...");
    # "Kullanım:" altındaki komut, "JSON şeması:" altındaki örnek ya da büyük harfli yeni satır kendi satırında kalır.
    if prev.endswith(':'):
        word = cur.split(' ', 1)[0]
        return cur[0] in LOWER and word.isalpha() and '   ' not in cur
    if LIST_ITEM.match(cur) or cur[0] in '<@{}[]`|#=' or cur.endswith(';') or cur.endswith('{') or cur == '}':
        return False
    # Hizalanmış sütunlar (ayar tablosu, örnek) satır satır kalır.
    if '   ' in prev or '   ' in cur:
        return False
    first = cur[0]
    if first in LOWER or first.isdigit() or first == '(':
        return True

    # Ayraç ("---- Başlık ----") ve dosya adıyla biten satırdan sonra gelen büyük harfli satır yeni cümledir.
    if prev.endswith('--') or (first.isupper() and re.search(r'\.(cs|ts|tsx|html|css|json|md)$', prev)):
        return False
    # Büyük harfle başlayan ve iki noktayla biten kısa satır başlıktır ("İçerik:").
    return first.isupper() and len(prev) >= LONG_LINE and not cur.endswith(':')


def split_tags(lines):
    """/// <summary>Metin</summary> gibi satırları etiketler kendi satırında olacak şekilde böler."""
    out = []
    for line in lines:
        m = TAG.match(line)
        if m and m.group(3).strip():
            prefix, tag, rest = m.group(1), m.group(2), m.group(3).strip()
            out.append(f'{prefix}<{tag}>')
            close = f'</{tag}>'
            if rest.endswith(close):
                text = rest[:-len(close)].strip()
                if text:
                    out.append(f'{prefix}{text}')
                out.append(f'{prefix}{close}')
            else:
                out.append(f'{prefix}{rest}')
            continue
        m = CLOSE.match(line)
        if m and m.group(2).strip() and not m.group(2).lstrip().startswith('<'):
            out.append(f'{m.group(1)}{m.group(2).strip()}')
            out.append(f'{m.group(1)}</{m.group(3)}>')
            continue
        out.append(line)
    return out


def comment_text(line, marker):
    """Satır bu yorum türündense (girinti, işaretten sonraki metin); değilse None."""
    s = line.lstrip()
    if marker == '///':
        return s[3:].strip() if s.startswith('///') else None
    if marker == '//':
        return s[2:].strip() if s.startswith('//') and not s.startswith('///') else None
    if marker == '*':
        if s.startswith('*/'):
            return None
        return s[1:].strip() if s.startswith('*') else None
    return None


def join_run(lines, marker):
    """Aynı türdeki ardışık yorum satırlarında devam satırlarını bir üst satıra ekler."""
    out = []
    for line in lines:
        cur = comment_text(line, marker)
        if out and cur is not None:
            prev = comment_text(out[-1], marker)
            same_indent = marker == '*' or (len(out[-1]) - len(out[-1].lstrip())) == (len(line) - len(line.lstrip()))
            if prev is not None and same_indent and is_continuation(prev, cur):
                if os.environ.get('COMMENT_LAYOUT_DEBUG'):
                    print(f'{prev[-50:]!r} + {cur[:50]!r}', file=sys.stderr)
                out[-1] = out[-1].rstrip() + ' ' + cur
                continue
        out.append(line)
    return out


def process(text):
    lines = text.split('\n')
    out = []
    i = 0
    in_raw = False
    while i < len(lines):
        line = lines[i]
        s = line.strip()
        if in_raw or line.count('"""') % 2 == 1:
            if line.count('"""') % 2 == 1:
                in_raw = not in_raw
            out.append(line)
            i += 1
            continue
        # /* ... */ çok satırlı blok: açılış satırı yalnızca "/*" ya da "/**"
        if s in ('/*', '/**'):
            j = i + 1
            while j < len(lines) and '*/' not in lines[j]:
                j += 1
            block = lines[i + 1:j]
            out.append(line)
            out.extend(join_run(block, '*'))
            i = j
            continue
        for marker in ('///', '//'):
            if comment_text(line, marker) is not None:
                j = i
                while j < len(lines) and comment_text(lines[j], marker) is not None:
                    j += 1
                run = lines[i:j]
                if marker == '///':
                    run = split_tags(run)
                out.extend(join_run(run, marker))
                i = j
                break
        else:
            out.append(line)
            i += 1
    return '\n'.join(out)


def files(args):
    if args:
        yield from (os.path.abspath(a) for a in args)
        return
    for scope, exts in SCOPES:
        for dirpath, dirnames, filenames in os.walk(os.path.join(ROOT, scope)):
            dirnames[:] = [d for d in dirnames if d not in SKIPDIR]
            for f in sorted(filenames):
                if f.endswith(exts):
                    yield os.path.join(dirpath, f)


def code_only(text):
    """Yorum satırları çıkarılmış metin; düzeltmenin kodu değiştirmediğini doğrulamak için."""
    keep = []
    in_block = False
    for line in text.split('\n'):
        s = line.strip()
        if in_block:
            in_block = '*/' not in s
            continue
        if s in ('/*', '/**'):
            in_block = True
            continue
        if s.startswith('//'):
            continue
        keep.append(line)
    return '\n'.join(keep)


def main():
    apply = '--apply' in sys.argv
    args = [a for a in sys.argv[1:] if a != '--apply']
    bad = []
    for path in files(args):
        with open(path, encoding='utf-8-sig' if path.endswith('.cs') else 'utf-8') as f:
            raw = f.read()
        fixed = process(raw)
        if fixed == raw:
            continue
        if code_only(fixed) != code_only(raw):
            print(f'{os.path.relpath(path, ROOT)}: düzeltme kodu değiştirirdi, atlandı', file=sys.stderr)
            continue
        bad.append(os.path.relpath(path, ROOT))
        if apply:
            with open(path, 'rb') as f:
                bom = f.read(3) == b'\xef\xbb\xbf'
            with open(path, 'w', encoding='utf-8-sig' if bom else 'utf-8', newline='') as f:
                f.write(fixed)
    if not bad:
        print('Yorum satırları kurala uygun.')
        return 0
    verb = 'düzeltildi' if apply else 'kurala uymuyor (düzeltmek için --apply)'
    for b in bad:
        print(f'{b}: {verb}')

    return 0 if apply else 1


if __name__ == '__main__':
    sys.exit(main())