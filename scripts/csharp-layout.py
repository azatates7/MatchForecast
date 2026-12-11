#!/usr/bin/env python3
"""
C# satır düzeni kuralları (docs/coding-standards.md "if / else / return yazımı"):
  1. if / else if / else gövdesi kendi satırında: "if (x) return;" yerine
         if (x)
             return;
  2. if / else zinciri bittikten sonra aynı girintide başka bir deyim geliyorsa araya boş satır.
  3. return'den önce aynı girintide başka bir deyim varsa araya boş satır (bloğun ilk satırı, yorum, case etiketi ve
     tek satırlık if gövdesi hariç).
Yalnızca satır bölme ve boş satır ekleme yapar; kodun anlamı değişmez (betik bunu boşluksuz metni karşılaştırarak doğrular).
Ham metin ("\"\"\"") ve /* */ yorumlarının içine dokunmaz. Migrations, bin, obj atlanır.
Kullanım: python3 scripts/csharp-layout.py                       denetler, kurala uymayan varsa listeler ve 1 ile çıkar
          python3 scripts/csharp-layout.py --apply               tüm backend'i düzeltir
          python3 scripts/csharp-layout.py --apply Dosya.cs ...  yalnızca verilen dosyaları düzeltir
"""
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SKIPDIR = {'bin', 'obj', 'Migrations', 'node_modules', '.git'}
HEADER = re.compile(r'^(\s*)(?:else\s+)?if\s*\(')
ELSE_INLINE = re.compile(r'^(\s*)else\s+(?!if\b)(?!\{)(\S.*)$')
NO_BLANK_BEFORE = ('}', ')', ']', 'else', 'catch', 'finally', 'case ', 'default:', 'default :')


def indent(line):
    return len(line) - len(line.lstrip(' '))


def code_mask(lines):
    """Her satır için True: kod satırı (ham metin ya da çok satırlı yorum içinde değil)."""
    mask = []
    in_raw = in_comment = False
    for line in lines:
        s = line.strip()
        mask.append(not in_raw and not in_comment)
        if in_comment:
            if '*/' in s:
                in_comment = False
            continue
        if line.count('"""') % 2 == 1:
            in_raw = not in_raw
            continue
        if in_raw:
            continue
        if s.startswith('/*') and '*/' not in s:
            in_comment = True
    return mask


def close_paren(line, start):
    """line[start] '(' ise eşleşen ')' indeksi; dizgileri atlar. Aynı satırda kapanmıyorsa -1."""
    depth = 0
    i = start
    quote = None
    while i < len(line):
        c = line[i]
        if quote:
            if c == '\\':
                i += 2
                continue
            if c == quote:
                quote = None
        elif c in '"\'':
            quote = c
        elif c == '(':
            depth += 1
        elif c == ')':
            depth -= 1
            if depth == 0:
                return i
        i += 1
    return -1


def split_inline(lines, mask):
    """Kural 1: if (...) deyim;  /  else deyim;  gövdeyi alt satıra alır."""
    out = []
    for line, code in zip(lines, mask):
        if code:
            m = HEADER.match(line)
            if m:
                p = close_paren(line, line.index('(', m.end() - 1))
                rest = line[p + 1:].strip() if p != -1 else ''
                if rest and not rest.startswith(('{', '//')) and rest.endswith(';'):
                    pad = ' ' * indent(line)
                    out += [line[:p + 1].rstrip(), pad + '    ' + rest]
                    continue
            m = ELSE_INLINE.match(line)
            if m and m.group(2).endswith(';'):
                pad = m.group(1)
                out += [pad + 'else', pad + '    ' + m.group(2).strip()]
                continue
        out.append(line)
    return out


def matching_brace(lines, start):
    """lines[start] '{' satırıysa eşleşen '}' satırının indeksi (kaba sayım; dizgi içi süslü parantez nadirdir)."""
    depth = 0
    for j in range(start, len(lines)):
        s = re.sub(r'"(?:[^"\\]|\\.)*"|\'(?:[^\'\\]|\\.)*\'', '', lines[j].split('//')[0])
        depth += s.count('{') - s.count('}')
        if depth == 0:
            return j
    return len(lines) - 1


def blank_lines(lines, mask):
    """Kural 2 ve 3: if zincirinden sonra ve return'den önce boş satır."""
    insert = set()
    n = len(lines)
    for i, line in enumerate(lines):
        if not mask[i] or not line.strip():
            continue
        s = line.strip()
        ind = indent(line)

        if HEADER.match(line) and not s.startswith('else'):
            j = i + 1
            while j < n:
                t = lines[j].strip()
                if not t:
                    break
                if indent(lines[j]) > ind:
                    j += 1
                elif t == '{' and indent(lines[j]) == ind:
                    j = matching_brace(lines, j) + 1
                elif t.startswith('else') and indent(lines[j]) == ind:
                    j += 1
                else:
                    break
            if j < n and j > i + 1 and mask[j]:
                t = lines[j].strip()
                if t and indent(lines[j]) == ind and not t.startswith(NO_BLANK_BEFORE):
                    insert.add(j)

        if s.startswith('return') and re.match(r'return\b', s):
            k = i - 1
            if k >= 0 and lines[k].strip() and mask[k]:
                p = lines[k].strip()
                if (indent(lines[k]) >= ind and not p.endswith(('{', ':')) and p != '{'
                        and not p.startswith(('//', '/*', '*', '[', '#', 'case ', 'default'))):
                    insert.add(i)
    if not insert:
        return lines
    out = []
    for i, line in enumerate(lines):
        if i in insert:
            out.append('')
        out.append(line)
    return out


def fix(text):
    lines = text.split('\n')
    lines = split_inline(lines, code_mask(lines))
    lines = blank_lines(lines, code_mask(lines))
    return '\n'.join(lines)


def all_files():
    for base, dirs, files in os.walk(os.path.join(ROOT, 'backend')):
        dirs[:] = [d for d in dirs if d not in SKIPDIR]
        for f in files:
            if f.endswith('.cs'):
                yield os.path.join(base, f)


def main():
    apply = '--apply' in sys.argv
    given = [os.path.abspath(a) for a in sys.argv[1:] if not a.startswith('--')]
    bad = []
    for path in given or all_files():
        with open(path, encoding='utf-8') as h:
            text = h.read()
        fixed = fix(text)
        if fixed == text:
            continue
        if re.sub(r'\s', '', fixed) != re.sub(r'\s', '', text):
            sys.exit(f'{path}: düzeltme yalnızca boşluk olmalıydı, dosya değiştirilmedi')
        rel = os.path.relpath(path, ROOT)
        bad.append((rel, sum(1 for a in fixed.split('\n')) - text.count('\n') - 1))
        if apply:
            with open(path, 'w', encoding='utf-8') as h:
                h.write(fixed)
    for rel, added in bad:
        print(f'{rel}: {added} satır {"eklendi" if apply else "eklenmeli"}')
    if bad and not apply:
        print(f'\n{len(bad)} dosya if / else / return satır düzenine uymuyor. Düzeltmek için: python3 scripts/csharp-layout.py --apply')
        sys.exit(1)


if __name__ == '__main__':
    main()