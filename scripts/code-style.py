#!/usr/bin/env python3
"""
Kod yazım kuralları: Java (backendv2), .NET (backend), React (frontend), Angular (frontend-angular) ve Python tek dosyada. Ayrıntı: docs/coding-standards.md

Kurallar (--rule):
  questions  soru işaretinden önce boşluk ("neden favori ?"); yorumlar, arayüz metinleri ve belgeler
  layout     if / else gövdesi kendi satırında; if zincirinden sonra ve return'den önce boş satır
  comments   cümlenin devamı aynı satırda, <summary> kendi satırında, yorumun ilk harfi büyük
  arrow      ok karakteri (U+2192) yerine "=>"
  naming     kısaltılmış ad yok: ct => cancellationToken, cts => cancellationTokenSource, tz => timeZone. Yalnızca .NET'te düzeltilir;
             diğer dillerde tanımlar listelenir (derleyici denetimi olmayan yerde ad değiştirmek güvenli değil)
Diller (--lang): java, net, react, angular, python, other (belgeler, yapılandırma, kabuk betikleri)

Zorunlu ve uyarı: ENFORCED tablosundaki kural / dil çiftleri zorunludur, uyulmazsa betik 1 ile çıkar. Diğerleri (eski kodu henüz çevrilmemiş olanlar)
yalnızca sayılır. "--apply" tek başına yalnızca zorunlu çiftleri düzeltir; uyarı olanlar "--rule" ile tek tek
ya da "--all" ile hepsi birden istenirse düzeltilir.

Kullanım: python3 scripts/code-style.py                                   hepsini denetler
          python3 scripts/code-style.py --rule arrow --diff [yol...]      yapılacak değişikliği gösterir, dosyaya dokunmaz
          python3 scripts/code-style.py --rule layout --lang java --list  uymayan dosyaları listeler (uyarı olanlar dahil)
          python3 scripts/code-style.py --apply [yol...]                  zorunlu kuralları düzeltir (yol verilmezse bütün depo)
          python3 scripts/code-style.py --all --diff                      zorunlu ve uyarı olan bütün değişiklikleri gösterir
          python3 scripts/code-style.py --all --apply                     zorunlu ve uyarı olan bütün kuralları tek seferde düzeltir
          COMMENT_LAYOUT_DEBUG=1 ile birleştirilen her yorum satırı stderr'e yazılır.
Uygulanmış migration'lar, üretilen dosyalar ve git'in yok saydığı dosyalar atlanır.
"""
import argparse
import ast
import difflib
import os
import re
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SKIP = re.compile(r'(^|/)(Migrations|db/migration|node_modules|dist|bin|obj|coverage|\.angular)/|(^|/)package-lock\.json$')
LANGS = ('java', 'net', 'react', 'angular', 'python', 'other')
# Eski kodu kurala uyan çiftler. Bir dilin kodu çevrilince buraya eklenir.
ENFORCED = {
    'questions': {'java', 'net', 'react', 'angular', 'python', 'other'},
    'layout': {'java', 'net', 'python'},
    'comments': {'net', 'react', 'angular', 'python', 'other'},
    'arrow': set(),
    'naming': set(),
}


def language(path):
    """Dosyanın dili; hiçbirine girmeyen (belge, yapılandırma, kabuk betiği) "other"."""
    if path.endswith('.py'):
        return 'python'

    if path.endswith('.java') or path.startswith('backendv2/'):
        return 'java'

    if path.endswith('.cs') or path.startswith('backend/'):
        return 'net'

    if path.startswith('frontend-angular/'):
        return 'angular'

    return 'react' if path.startswith('frontend/') else 'other'


def extension(path):
    return os.path.splitext(path)[1]


# ---------------------------------------------------------------- questions
# .py: yalnızca "#" yorumları ve belge metinleri; .java: yorumlar.
QUESTION_EXTS = {'.cs', '.java', '.ts', '.tsx', '.html', '.css', '.py', '.md', '.json', '.properties', '.yml', '.yaml', '.sh', '.xml', '.csproj', '.props',
                 '.conf', '.sql', '.env', '.example'}
HASH_COMMENT_EXTS = {'.yml', '.yaml', '.sh', '.properties', '.conf', '.env', '.example', '.py'}
NULLABLE_TYPES = {'string', 'int', 'bool', 'double', 'long', 'decimal', 'float', 'object', 'byte', 'short', 'char', 'uint', 'ulong', 'DateTime', 'DateOnly',
                  'TimeSpan', 'Guid', 'DateTimeOffset', 'JsonElement', 'TimeProvider', 'T', 'number', 'boolean'}
# Harf, rakam, kapanan parantez ya da tırnaktan sonra gelen ve arkasında boşluk / satır sonu / noktalama olan soru işareti.
QUESTION = re.compile(r"""(?<=[\wçğıöşüÇĞİÖŞÜâîû\)»”'\"’…])\?(?=$|[\s'\"`)<,.;:*»”]|\s)""")
LAST_WORD = re.compile(r'([\wçğıöşüÇĞİÖŞÜ]+)$')


def is_nullable(line, i):
    """Yorumda geçen nullable tip ya da kod adı mı (string?, NextMatch?, topPick?): bunlara boşluk eklenmez."""
    m = LAST_WORD.search(line[:i])
    word = m.group(1) if m else ''

    return word in NULLABLE_TYPES or bool(re.match(r'^[A-Z][a-z]+[A-Z]|^[a-z]+[A-Z]', word))


def docstring_lines(text):
    """Python belge metinlerinin satır numaraları (0'dan)."""
    try:
        tree = ast.parse(text)
    except SyntaxError:
        return set()
    out = set()
    for node in ast.walk(tree):
        if isinstance(node, (ast.Module, ast.FunctionDef, ast.ClassDef)) and ast.get_docstring(node, clean=False) is not None:
            out.update(range(node.body[0].lineno - 1, node.body[0].end_lineno))

    return out


def question_spans(path, ext, line):
    """Satırın denetlenecek aralıkları: yorum, arayüz metni, belge."""
    if ext == '.md':
        return [(0, len(line))]

    s = line.lstrip()
    if ext == '.py':
        at = 0 if s.startswith('#') else trailing_at(line, '#')

        return [(at, len(line))] if at >= 0 else []

    slashes = [k for k in (line.find('///'), line.find('//')) if k != -1 and not re.search(r'https?:$', line[:k])]
    spans = []
    if s.startswith(('*', '/*', '<!--')) or (s.startswith('#') and ext in HASH_COMMENT_EXTS):
        spans = [(0, len(line))]
    elif slashes:
        spans = [(min(slashes), len(line))]

    if ext == '.html':
        if '<!--' in line:
            spans = [(line.find('<!--'), len(line))]

        if not s.startswith(('@', '}')):
            spans += [m.span(1) for m in re.finditer(r'>([^<>{}]*)<', line)]
    elif os.path.basename(path) == 'messages.ts':
        spans += [m.span() for m in re.finditer(r"'([^'\\]|\\.)*'", line)]
    elif ext in ('.cs', '.java'):
        # Kullanıcıya gösterilen metinler (Lang.T, hata açıklaması): boşluk içeren cümleler.
        spans += [m.span() for m in re.finditer(r'"([^"\\]|\\.)*"', line) if ' ' in m.group(0) and re.search(r'[a-zçğıöşü]\?("|\s)', m.group(0))]

    return spans


def fix_questions(path, text):
    ext = extension(path)
    if (ext not in QUESTION_EXTS and os.path.basename(path) not in ('.env.example', '.editorconfig')) or '/wwwroot/' in path:
        return text, 0, []

    docs = docstring_lines(text) if ext == '.py' else set()
    out, count, in_fence = [], 0, False
    for number, line in enumerate(text.split('\n')):
        fence = ext == '.md' and line.strip().startswith('```')
        in_fence ^= fence
        if fence or in_fence:
            out.append(line)
            continue

        excluded = [m.span() for m in re.finditer(r'https?://\S+|`[^`]*`' + (r'|\]\([^)]*\)' if ext == '.md' else ''), line)]
        chars = list(line)
        for start, end in [(0, len(line))] if number in docs else question_spans(path, ext, line):
            for m in QUESTION.finditer(line, start, end):
                i = m.start()
                if chars[i] != '?' or any(a <= i < b for a, b in excluded) or line[i + 1:i + 2] in ('?', '.') or is_nullable(line, i):
                    continue

                chars[i] = ' ?'
                count += 1
        out.append(''.join(chars))

    return '\n'.join(out), count, []


# ---------------------------------------------------------------- layout
HEADER = re.compile(r'^(\s*)(?:\}\s*)?(?:else\s+)?if\s*\(')
ELSE_INLINE = re.compile(r'^(\s*(?:\}\s*)?)else\s+(?!if\b)(?!\{)(\S.*)$')
NO_BLANK_BEFORE = ('}', ')', ']', 'else', 'catch', 'finally', 'case ', 'default:', 'default :')
# Satırın devamı aşağıda: noktalı virgülsüz yazılan TypeScript'te gövde bu satırda bitmiyor demektir.
OPEN_END = ('{', '(', '[', ',', '=>', '&&', '||', '?', ':', '=', '+')


def indent(line):
    return len(line) - len(line.lstrip(' '))


def code_mask(lines, raw='"""'):
    """Her satır için True: kod satırı (ham / şablon metin ya da çok satırlı yorum içinde değil)."""
    mask = []
    in_raw = in_comment = False
    for line in lines:
        s = line.strip()
        mask.append(not in_raw and not in_comment)
        if in_comment:
            if '*/' in s:
                in_comment = False

            continue

        if line.count(raw) % 2 == 1:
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


def is_whole_body(rest, semicolons):
    """if (...) / else sonrasındaki metin aynı satırda biten bir deyim mi ?"""
    if not rest or rest.startswith(('{', '//', '/*', '&&', '||')):
        return False

    return rest.endswith(';') or (not semicolons and not rest.endswith(OPEN_END))


def split_inline(lines, mask, step, semicolons):
    """if (...) deyim;  /  else deyim;  gövdeyi alt satıra alır."""
    out = []
    for line, code in zip(lines, mask):
        if code:
            m = HEADER.match(line)
            if m:
                p = close_paren(line, line.index('(', m.end() - 1))
                rest = line[p + 1:].strip() if p != -1 else ''
                if is_whole_body(rest, semicolons):
                    out += [line[:p + 1].rstrip(), ' ' * (indent(line) + step) + rest]
                    continue

            m = ELSE_INLINE.match(line)
            if m and is_whole_body(m.group(2), semicolons):
                out += [m.group(1) + 'else', ' ' * (indent(line) + step) + m.group(2).strip()]
                continue

        out.append(line)

    return out


def header_end(lines, i):
    """if koşulunun kapandığı satır (koşul birden çok satıra yayılabilir)."""
    depth = 0
    for j in range(i, min(len(lines), i + 30)):
        s = re.sub(r'"(?:[^"\\]|\\.)*"|\'(?:[^\'\\]|\\.)*\'', '', lines[j])
        depth += s.count('(') - s.count(')')
        if depth <= 0:
            return j

    return i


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
    """If zincirinden sonra ve return'den önce boş satır."""
    insert = set()
    n = len(lines)
    for i, line in enumerate(lines):
        if not mask[i] or not line.strip():
            continue

        s = line.strip()
        ind = indent(line)

        if HEADER.match(line) and not s.startswith(('else', '}')):
            j = i + 1
            # Süslü parantezi if satırında açılan yazım (Java, TypeScript): zincirin son "}" satırına kadar gidilir.
            end = header_end(lines, i)
            if lines[end].rstrip().endswith('{'):
                j = matching_brace(lines, end) + 1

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


def python_layout(text):
    """Python: "if x: return" gövdesi alt satıra; if zincirinden sonra ve return'den önce boş satır."""
    try:
        tree = ast.parse(text)
    except SyntaxError:
        return text

    lines, edits = text.split('\n'), {}
    for node in ast.walk(tree):
        for body in (getattr(node, name, None) for name in ('body', 'orelse', 'finalbody')):
            if not isinstance(body, list):
                continue

            for previous, current in zip(body, body[1:]):
                above = lines[current.lineno - 2]
                if isinstance(previous, ast.If) or isinstance(current, ast.Return):
                    if previous.end_lineno == current.lineno - 1 and above.strip():
                        edits[current.lineno - 1] = None
            # Aynı satıra yazılmış gövde: "if x: return" / "else: return".
            if isinstance(node, ast.If) and body and lines[body[0].lineno - 1][:body[0].col_offset].strip() and not isinstance(body[0], ast.If):
                edits[body[0].lineno - 1] = body[0].col_offset

    for number in sorted(edits, reverse=True):
        column = edits[number]
        if column is None:
            lines.insert(number, '')
            continue

        line = lines[number]
        # Konum bayt cinsindendir; Türkçe harfli satırda karaktere çevrilir.
        column = len(line.encode('utf-8')[:column].decode('utf-8'))
        lines[number:number + 1] = [line[:column].rstrip(), ' ' * (indent(line) + 4) + line[column:]]

    return '\n'.join(lines)


def fix_layout(path, text):
    ext = extension(path)
    if ext == '.py':
        fixed = python_layout(text)
    elif ext in ('.cs', '.java', '.ts', '.tsx'):
        script = ext in ('.ts', '.tsx')
        raw = '`' if script else '"""'
        lines = text.split('\n')
        lines = split_inline(lines, code_mask(lines, raw), 2 if script else 4, not script)
        fixed = '\n'.join(blank_lines(lines, code_mask(lines, raw)))
    else:
        return text, 0, []

    # Düzeltme yalnızca boşluk olmalı; değilse dosyaya dokunulmaz.
    if re.sub(r'\s', '', fixed) != re.sub(r'\s', '', text):
        return text, 0, ['satır düzeni düzeltmesi kodu değiştirirdi, atlandı']

    return fixed, fixed.count('\n') - text.count('\n'), []


# ---------------------------------------------------------------- comments
# Kodda sık geçen ama dosyada ad olarak geçmeyebilecek kelimeler (araç, anahtar kelime, birim): yorum bunlarla başlıyorsa büyütülmez.
CODE_WORDS = {'if', 'else', 'for', 'foreach', 'while', 'return', 'var', 'let', 'const', 'null', 'undefined', 'true', 'false', 'new', 'this',
              'await', 'async', 'import', 'export', 'function', 'typeof', 'void', 'int', 'string', 'bool', 'id', 'url', 'npm', 'npx',
              'git', 'dotnet', 'docker', 'python', 'python3', 'bash', 'curl', 'sudo', 'echo', 'http', 'https', 'www', 'eslint',
              'prettier', 'ts', 'tsc', 'ng', 'vite', 'json', 'yaml', 'css', 'html', 'px', 'rem', 'em', 'vh', 'vw', 'nginx', 'redis',
              'img', 'reep'}
COMMENT_LINE = {'.cs', '.java', '.ts', '.tsx', '.css'}
WORD = re.compile(r'[a-zçğıöşüA-ZÇĞİÖŞÜâîû]+')
STRINGS = re.compile(r'"(?:\\.|[^"\\\n])*"|\'(?:\\.|[^\'\\\n])*\'|`[^`]*`')
LOWER = 'abcçdefgğhıijklmnoöprsştuüvyzqwx'
LIST_ITEM = re.compile(r'^([-*•]|\d+[.)])\s')
TAG = re.compile(r'^(\s*///\s*)<(summary|remarks)>(.*)$')
DOC_PREFIX = re.compile(r'[ \t]*///[ \t]*')
LONG_LINE = 50


def looks_like_code(text):
    """Yorumdaki kod satırı mı ("x = 1;", "foo(bar)", "return x;", "var a = …", "{", "}") ?"""
    # Çağrıda parantez ada bitişiktir ("foo(bar)"); "metriği (OTel ..." düzyazıdır.
    return bool(re.match(r'(var|let|const|return|await|using|if|for|foreach|new)\s|[\w.\[\]]+(\(|\s*=(?![=>])|\s*=>)', text)) \
        or text.endswith('{') or text == '}'


def is_continuation(prev, cur):
    """prev / cur: iki ardışık yorum satırının metni (işaretsiz). cur, prev'in devamı mı ?"""
    if not prev or not cur:
        return False
    # Yorumdaki kod satırının arkasına metin eklenmez.
    if looks_like_code(prev):
        return False
    # Nokta, soru, ünlem ile biten satırdan sonra yeni cümle başlar (her cümle kendi satırında kalabilir).
    if prev[-1] in '.!?{}' or prev.startswith('<'):
        return False
    # İki noktadan sonra yalnızca küçük harfli düz kelimeyle süren cümle birleşir ("yazılmaz: misafir sınırları ...");
    # "Kullanım:" altındaki komut, "JSON şeması:" altındaki örnek ya da büyük harfli yeni satır kendi satırında kalır.
    if prev.endswith(':'):
        word = cur.split(' ', 1)[0]

        return cur[0] in LOWER and word.isalpha() and '   ' not in cur

    if LIST_ITEM.match(cur) or cur[0] in '<@{}[]`|#=' or looks_like_code(cur):
        return False
    # Hizalanmış sütunlar (ayar tablosu, örnek) satır satır kalır.
    if '   ' in prev or '   ' in cur:
        return False

    first = cur[0]
    # Noktalı virgülden sonra alt satıra inip küçük harfle süren satır aynı cümlenin devamıdır ("...alınabildiyse atlanır;" + "alınamadıysa ...").
    if prev[-1] == ';':
        return first in LOWER and not looks_like_code(prev)

    if first in LOWER or first.isdigit() or first == '(':
        return True

    # Tırnakla başlayan satır, üst satır cümlenin ortasında bittiyse devamdır ("... yalnızca formu taşıyan" + "\"bilgi alınamadı\" raporu").
    if first in '"\'“‘«' and (prev[-1] in LOWER or prev[-1].isdigit() or prev[-1] in ',)'):
        return True

    # Ayraç ("---- Başlık ----") ve dosya adıyla biten satırdan sonra gelen büyük harfli satır yeni cümledir.
    if prev.endswith('--') or (first.isupper() and re.search(r'\.(cs|ts|tsx|html|css|json|md)$', prev)):
        return False
    # Büyük harfle başlayan ve iki noktayla biten kısa satır başlıktır ("İçerik:").
    return first.isupper() and len(prev) >= LONG_LINE and not cur.endswith(':')


def close_tag(line):
    """"/// Metin</summary>" satırı: (önek, metin, etiket); değilse None. Regex yerine endswith: "(.*\\S)\\s*" geri izlemesi olmasın (Sonar S8786)."""
    s = line.rstrip()
    for tag in ('summary', 'remarks'):
        close = f'</{tag}>'
        if not s.endswith(close):
            continue

        body = s[:-len(close)]
        m = DOC_PREFIX.match(body)
        if not m:
            return None

        text = body[m.end():].strip()

        return (m.group(0), text, tag) if text else None

    return None


def strip_block_comments(text):
    """/* ... */ bloklarını boşlukla değiştirir. re.sub(r'/\\*.*?\\*/', re.S) kapanmayan blokta her başlangıçtan metin sonuna kadar tarar (karesel); find ile tek geçiş."""
    out = []
    i = 0
    while True:
        start = text.find('/*', i)
        if start < 0:
            out.append(text[i:])

            return ''.join(out)

        end = text.find('*/', start + 2)
        if end < 0:
            out.append(text[i:])

            return ''.join(out)

        out.append(text[i:start])
        out.append(' ')
        i = end + 2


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

        closed = close_tag(line)
        if closed and not closed[1].startswith('<'):
            prefix, text, tag = closed
            out.append(f'{prefix}{text}')
            out.append(f'{prefix}</{tag}>')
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


def join_comments(text):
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


def trailing_at(line, marker):
    """Satır sonundaki yorumun işaretinin yeri (kod + boşluk + işaret); işaret bir metnin içindeyse ya da yoksa -1."""
    start = 0
    while True:
        i = line.find(marker, start)
        if i <= 0:
            return -1

        prefix = line[:i]
        if prefix[-1] in ' \t' and prefix.strip() and not (marker == '//' and line.startswith('///', i)):
            unescaped = re.sub(r'\\.', '', prefix)
            if all(unescaped.count(q) % 2 == 0 for q in '"\'`') and '/*' not in prefix:
                return i

        start = i + len(marker)


def code_words(text, hash_style):
    """Dosyanın kodunda geçen küçük harfle başlayan adlar (yorumlar ve metinler çıkarılmış); bunlarla başlayan yorum büyütülmez."""
    if not hash_style:
        text = strip_block_comments(text)

    keep = []
    for line in text.split('\n'):
        s = line.lstrip()
        marker = '#' if hash_style else '//'
        if s.startswith(marker):
            continue

        i = trailing_at(line, marker)
        keep.append(line if i < 0 else line[:i])

    code = '\n'.join(keep)
    # Boşluk içermeyen metin değerleri de koddur (adres, anahtar, kullanıcı adı: "action=wbgetentities", "ali"); cümle olan metinler sayılmaz.
    literal = ' '.join(m.group(0) for m in STRINGS.finditer(code) if ' ' not in m.group(0))

    return set(re.findall(r'(?<![\w])[a-zçğıöşü][\wçğıöşü]*', STRINGS.sub(' ', code) + ' ' + literal))


def upper_first(text, words):
    """Yorum metninin (işaretsiz) ilk harfini büyütür; madde başından sonraki harfe bakar. Büyütülmeyecekse aynen döner."""
    lead = len(text) - len(text.lstrip(' '))
    if lead >= 2:
        return text

    body = text[lead:]
    bullet = LIST_ITEM.match(body)
    offset = lead + (bullet.end() if bullet else 0)
    rest = text[offset:]
    if not rest or rest[0] not in LOWER:
        return text
    # Yorumdaki kod satırı ("x = 1;", "foo(bar)", "items[0]") olduğu gibi kalır.
    if looks_like_code(rest):
        return text

    word = rest.split(' ', 1)[0]
    core = WORD.match(word).group(0)
    tail = word[len(core):]
    if not core.islower() or core in CODE_WORDS or core in words:
        return text

    if tail and tail not in (',', '.', ';', '!', '?', '…', ')') and not tail.startswith(("'", '’')):
        return text

    first = {'i': 'İ', 'ı': 'I'}.get(rest[0], rest[0].upper())

    return text[:offset] + first + rest[1:]


def capitalize(text, hash_style):
    """3. kural: yorumların ilk harfi büyük (tam satır, blok, madde, satır sonu)."""
    words = code_words(text, hash_style)
    out = []
    in_block = in_raw = False
    for line in text.split('\n'):
        if not hash_style and (in_raw or line.count('"""') % 2 == 1):
            if line.count('"""') % 2 == 1:
                in_raw = not in_raw

            out.append(line)
            continue

        s = line.lstrip()
        indent = line[:len(line) - len(s)]
        if hash_style:
            if s.startswith('#!'):
                out.append(line)
                continue

            if s.startswith('# '):
                out.append(indent + '# ' + upper_first(s[2:], words))
                continue

            if s.startswith('#'):
                out.append(line)
                continue

            i = trailing_at(line, '#')
            if i > 0 and line[i + 1:i + 2] == ' ':
                line = line[:i + 2] + upper_first(line[i + 2:], words)

            out.append(line)
            continue

        if in_block:
            if '*/' in s:
                in_block = False

            if s.startswith('*') and not s.startswith('*/') and s[1:2] == ' ':
                line = indent + '* ' + upper_first(s[2:], words)

            out.append(line)
            continue

        if s.startswith('///') and s[3:4] == ' ':
            line = indent + '/// ' + upper_first(s[4:], words)
        elif s.startswith('//') and s[2:3] == ' ':
            line = indent + '// ' + upper_first(s[3:], words)
        elif s.startswith('/*'):
            mark = '/** ' if s.startswith('/** ') else '/* ' if s.startswith('/* ') else None
            if mark:
                line = indent + mark + upper_first(s[len(mark):], words)

            in_block = '*/' not in s
        else:
            i = trailing_at(line, '//')
            if i > 0 and line[i + 2:i + 3] == ' ':
                line = line[:i + 3] + upper_first(line[i + 3:], words)

        out.append(line)

    return '\n'.join(out)


def code_only(text, hash_style=False):
    """Yorumları (tam satır ve satır sonu) çıkarılmış metin; düzeltmenin kodu değiştirmediğini doğrulamak için."""
    keep = []
    in_block = False
    marker = '#' if hash_style else '//'
    for line in text.split('\n'):
        s = line.strip()
        if in_block:
            in_block = '*/' not in s
            continue

        if not hash_style and s.startswith('/*'):
            in_block = '*/' not in s
            continue

        if s.startswith(marker) and not s.startswith('#!'):
            continue

        i = trailing_at(line, marker)
        keep.append(line if i < 0 else line[:i].rstrip())

    return '\n'.join(keep)


def fix_comments(path, text):
    hashed = extension(path) in ('.sh', '.py') or path.startswith('.githooks/')
    if not hashed and (extension(path) not in COMMENT_LINE or not path.startswith(('backend/', 'backendv2/', 'frontend/src/', 'frontend-angular/src/'))):
        return text, 0, []

    fixed = capitalize(text if hashed else join_comments(text), hashed)
    if fixed == text:
        return text, 0, []

    if code_only(fixed, hashed) != code_only(text, hashed):
        return text, 0, ['yorum düzeltmesi kodu değiştirirdi, atlandı']

    changed = [op for op in difflib.SequenceMatcher(None, text.split('\n'), fixed.split('\n'), autojunk=False).get_opcodes() if op[0] != 'equal']

    return fixed, len(changed), []


# ---------------------------------------------------------------- arrow
ARROW = '\u2192'
ARROW_EXTS = {'.cs', '.java', '.ts', '.tsx', '.js', '.html', '.css', '.md', '.json', '.properties', '.yml', '.yaml', '.sh', '.py', '.sql', '.conf', '.xml', '.example'}


def is_key(text, i):
    """Klavye tuşu mu: hemen yanında sol ok (U+2190) var."""

    return '\u2190' in text[max(0, i - 4):i + 5]


def tsx_text(text):
    """JSX metni olan okların konumları: yorum, tırnak ve şablon metni dışında kalanlar."""
    token = re.compile(r"/\*.*?\*/|(?<!:)//[^\n]*|'(?:[^'\\\n]|\\.)*'|\"(?:[^\"\\\n]|\\.)*\"|`(?:[^`\\]|\\.)*`", re.S)
    covered = [m.span() for m in token.finditer(text)]

    return {i for i, c in enumerate(text) if c == ARROW and not any(a <= i < b for a, b in covered)}


def html_text(text):
    """HTML metni olan okların konumları: yorum, {{ }} ve etiket dışında kalanlar."""
    covered = [m.span() for m in re.finditer(r'<!--.*?-->|\{\{.*?\}\}|<[^<>]*>|<(script|style)\b.*?</\1>', text, re.S)]

    return {i for i, c in enumerate(text) if c == ARROW and not any(a <= i < b for a, b in covered)}


def fix_arrows(path, text):
    """C# XML yorumunda (///) ve HTML metninde "=&gt;", React JSX metninde {'=>'}, diğer her yerde "=>"."""
    ext = extension(path)
    if ext not in ARROW_EXTS or ARROW not in text:
        return text, 0, []

    special = tsx_text(text) if ext == '.tsx' else html_text(text) if ext == '.html' else set()
    out, manual, start = [], 0, 0
    for i, c in enumerate(text):
        if c != ARROW or is_key(text, i):
            continue

        line = text[text.rfind('\n', 0, i) + 1:i].lstrip()
        if ext == '.sh' and '#' not in line:
            manual += 1
            continue

        if i in special:
            new = "{'=>'}" if ext == '.tsx' else '=&gt;'
        else:
            new = '=&gt;' if ext == '.cs' and line.startswith('///') else '=>'

        out.append(text[start:i] + new)
        start = i + 1

    # Kabuk betiğinde tırnaksız ">" dosyaya yönlendirmedir; kodda kalan ok otomatik değişmez.
    notes = [f'{manual} ok kabuk betiğinde yorum dışında; elle düzeltin'] if manual else []

    return ''.join(out) + text[start:], len(out), notes


# ---------------------------------------------------------------- naming
RENAMES = {'ct': 'cancellationToken', 'cts': 'cancellationTokenSource', 'tz': 'timeZone'}
ALLOWED_TOKEN_NAMES = {'cancellationToken', 'stoppingToken', '_'}
OLD = re.compile(r'(?<![\w@.])(' + '|'.join(RENAMES) + r')(?!\w)')
DOC_NAME = re.compile(r'(\bname\s*=\s*")(' + '|'.join(RENAMES) + r')(")')
TICKED = re.compile(r'`(' + '|'.join(RENAMES) + r')`')
TOKEN_DECL = re.compile(r'\bCancellationToken\s+(?!cancellationToken\b|stoppingToken\b|_\b)([A-Za-z_]\w*)\s*(?=[,)=;])')
# Diğer dillerde kısaltılmış adla yapılan tanım: Java "ZoneId tz", TypeScript "const tz" / "(tz: string", Python "tz =".
SHORT = '|'.join(RENAMES)
DECLARED = {
    '.java': re.compile(r'\b[A-Z]\w*(?:<[^<>]*>)?\s+(' + SHORT + r')\s*(?=[,)=;:]|->)'),
    '.ts': re.compile(r'(?:\b(?:const|let|var)\s+|[(,]\s*)(' + SHORT + r')\s*(?=:\s*[A-Za-z]\w*\s*[,)=]|=[^=>])'),
    '.py': re.compile(r'^\s*(' + SHORT + r')\s*=[^=]', re.M),
}
DECLARED['.tsx'] = DECLARED['.ts']


def string_prefix(text, i):
    """C# metin başlangıcı i'de mi: $ / @ / $ önekleri ve tırnaklar ("…", @"…", $@"…", $$\"\"\"…). (uzunluk, $ sayısı, verbatim, tırnak sayısı) ya da None.
    Regex yerine elle sayılır: "(\\$*)(@?)(\\$*)" iki $ grubunu bölüşürken geri izliyordu (Sonar S8786)."""
    n = min(len(text), i + 40)
    j = i

    def run(ch):
        nonlocal j
        k = j
        while j < n and text[j] == ch:
            j += 1

        return j - k

    dollars = run('$')
    verbatim = j < n and text[j] == '@'
    if verbatim:
        j += 1

    dollars += run('$')
    quotes = run('"')

    return (j - i, dollars, verbatim, quotes) if quotes else None


def segments(text):
    """Metni (tür, parça) parçalarına böler: 'code', 'comment' ya da 'string'. Metin içi kod delikleri 'code' olur."""
    out = []
    i, n = 0, len(text)
    start = 0

    def flush(kind, end):
        if end > start:
            out.append((kind, text[start:end]))

    while i < n:
        c = text[i]
        if c == '/' and text.startswith('//', i):
            flush('code', i)
            j = text.find('\n', i)
            j = n if j < 0 else j
            out.append(('comment', text[i:j]))
            i = start = j
            continue

        if c == '/' and text.startswith('/*', i):
            flush('code', i)
            j = text.find('*/', i + 2)
            j = n if j < 0 else j + 2
            out.append(('comment', text[i:j]))
            i = start = j
            continue

        if c == "'":
            flush('code', i)
            j = i + 1
            while j < n and text[j] != "'":
                j += 2 if text[j] == '\\' else 1
            out.append(('string', text[i:j + 1]))
            i = start = j + 1
            continue

        m = string_prefix(text, i) if c in '$@"' else None
        if m and m[3] == 2:
            # Boş metin ("" ya da @"", $""): iki tırnak açılış değil, bütün metindir.
            flush('code', i)
            j = i + m[0]
            out.append(('string', text[i:j]))
            i = start = j
            continue

        if m and (m[3] == 1 or m[3] >= 3):
            flush('code', i)
            length, dollars, verbatim, quotes = m
            j = i + length
            if quotes >= 3:
                # Ham metin ("""..."""): aynı sayıda tırnakla kapanır; $ sayısı kadar süslü parantez kod deliği açar.
                close = '"' * quotes
                part_start = i
                while j < n and not text.startswith(close, j):
                    if dollars and text.startswith('{' * dollars, j) and not text.startswith('{' * (dollars + 1), j):
                        out.append(('string', text[part_start:j + dollars]))
                        j, hole = hole_end(text, j + dollars)
                        out.append(('code', hole))
                        part_start = j
                        continue

                    j += 1
                j = min(n, j + quotes)
                out.append(('string', text[part_start:j]))
            else:
                part_start = i
                while j < n:
                    ch = text[j]
                    if not verbatim and ch == '\\':
                        j += 2
                        continue

                    if ch == '"':
                        if verbatim and text.startswith('""', j):
                            j += 2
                            continue

                        j += 1
                        break

                    if dollars and ch == '{':
                        if text.startswith('{{', j):
                            j += 2
                            continue

                        out.append(('string', text[part_start:j + 1]))
                        j, hole = hole_end(text, j + 1)
                        out.append(('code', hole))
                        part_start = j
                        continue

                    j += 1
                out.append(('string', text[part_start:j]))

            i = start = j
            continue

        i += 1
    flush('code', n)

    return out


def hole_end(text, j):
    """Metin içi kod deliğinin sonu: eşleşen kapanan süslü parantez (iç içe parantez ve iç metinler sayılır)."""
    depth = 0
    k = j
    while k < len(text):
        ch = text[k]
        if ch == '"':
            # Delik içindeki basit metin ("a" ya da $"...") atlanır.
            k += 1
            while k < len(text) and text[k] != '"':
                k += 2 if text[k] == '\\' else 1
        elif ch == '{':
            depth += 1
        elif ch == '}':
            if depth == 0:
                return k, text[j:k]

            depth -= 1

        k += 1

    return k, text[j:k]


def rename(text):
    """(yeni metin, yorumda kalan geçişler, çakışma adayı yeni adlar)"""
    parts = segments(text)
    leftovers = []
    before_code = ''.join(p for kind, p in parts if kind == 'code')
    clash = sorted({new for old, new in RENAMES.items()
                    if re.search(r'(?<![\w.])' + old + r'(?!\w)', before_code)
                    and re.search(r'(?<![\w.])' + new + r'\b(?!\s*:(?!:))', before_code)})
    out = []
    for kind, p in parts:
        if kind == 'code':
            p = OLD.sub(lambda m: RENAMES[m.group(1)], p)
        elif kind == 'comment':
            p = DOC_NAME.sub(lambda m: m.group(1) + RENAMES[m.group(2)] + m.group(3), p)
            p = TICKED.sub(lambda m: '`' + RENAMES[m.group(1)] + '`', p)
            for m in re.finditer(r'(?<![\w@.])(' + '|'.join(RENAMES) + r")(?=['’]|\b)(?![\w])", p):
                leftovers.append(m.group(1))

        out.append(p)

    return ''.join(out), leftovers, clash


def fix_names(path, text):
    ext = extension(path)
    if ext in DECLARED:
        found = sorted(set(DECLARED[ext].findall(text)))

        return text, 0, [f'kısaltılmış ad: {name} ({RENAMES[name]} olmalı; elle düzeltin)' for name in found]

    if ext != '.cs':
        return text, 0, []

    fixed, leftovers, clash = rename(text)
    code = ''.join(p for kind, p in segments(fixed) if kind == 'code')
    notes = [f'CancellationToken "{m.group(1)}" adıyla tanımlı (cancellationToken olmalı; elle düzeltin)' for m in TOKEN_DECL.finditer(code)]
    if leftovers:
        notes.append(f'yorumda kısaltma kaldı ({", ".join(sorted(set(leftovers)))}); elle gözden geçirin')

    if fixed != text and clash:
        notes.append(f'ad çakışması olabilir: {", ".join(clash)}; derleyip kontrol edin')

    return fixed, sum(a != b for a, b in zip(text.split('\n'), fixed.split('\n'))), notes


# ---------------------------------------------------------------- Çalıştırma
RULES = {'questions': fix_questions, 'layout': fix_layout, 'comments': fix_comments, 'arrow': fix_arrows, 'naming': fix_names}


def tracked(paths):
    """Git'in izlediği ve yok saymadığı yeni dosyalar."""
    listed = subprocess.run(['git', 'ls-files', '-z', '--cached', '--others', '--exclude-standard', '--', *paths], cwd=ROOT,
                            capture_output=True, text=True, check=True).stdout

    return sorted(p for p in set(filter(None, listed.split('\0'))) if not SKIP.search(p) and os.path.isfile(os.path.join(ROOT, p)))


def main():
    parser = argparse.ArgumentParser(description='Kod yazım kuralları (Java, .NET, React, Angular, Python)')
    parser.add_argument('paths', nargs='*', help='dosya ya da klasör; verilmezse bütün depo')
    parser.add_argument('--rule', action='append', choices=RULES)
    parser.add_argument('--lang', action='append', choices=LANGS)
    parser.add_argument('--all', action='store_true', help='--apply ile: uyarı olan kuralları da düzelt')
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--diff', action='store_true', help='değişikliği göster')
    mode.add_argument('--list', action='store_true', help='uyarı olan dosyaları da listele')
    mode.add_argument('--apply', action='store_true', help='düzelt')
    args = parser.parse_args()

    wanted = args.all or bool(args.rule)
    warned, failed, fixed_files, skipped = {}, 0, 0, 0
    for path in tracked([os.path.relpath(os.path.abspath(p), ROOT) for p in args.paths]):
        lang = language(path)
        if args.lang and lang not in args.lang:
            continue

        full = os.path.join(ROOT, path)
        with open(full, 'rb') as f:
            data = f.read()
        try:
            text = data.decode('utf-8-sig')
        except UnicodeDecodeError:
            continue

        # Satır sonu ve BOM olduğu gibi kalır; kurallar "\n" ile çalışır.
        bom, crlf = data.startswith(b'\xef\xbb\xbf'), '\r\n' in text
        original = text = text.replace('\r\n', '\n') if crlf else text
        for name in args.rule or RULES:
            enforced = lang in ENFORCED[name]
            new, count, notes = RULES[name](path, text)
            if args.apply and not enforced and not wanted:
                skipped += count + len(notes)
                continue

            if count == 0 and not notes:
                continue

            for note in notes:
                if enforced or wanted:
                    print(f'{path}: {note}')
            total = count + len(notes)
            if args.apply:
                text = new
                continue

            if enforced:
                failed += total
            else:
                files, sum_ = warned.get((name, lang), (0, 0))
                warned[name, lang] = (files + 1, sum_ + total)

            if args.diff:
                sys.stdout.writelines(l if l.endswith('\n') else l + '\n' for l in difflib.unified_diff(
                    text.splitlines(True), new.splitlines(True), path, f'{path} ({name})', n=0))
            elif enforced or args.list:
                print(f'{path}: {name} ({total})')

        if args.apply and text != original:
            fixed_files += 1
            with open(full, 'wb') as f:
                f.write((b'\xef\xbb\xbf' if bom else b'') + (text.replace('\n', '\r\n') if crlf else text).encode('utf-8'))

    if args.apply:
        print(f'{fixed_files} dosya düzeltildi.')
        if skipped:
            print(f'{skipped} uyarı düzeltilmedi (zorunlu değil). Görmek için: --all --diff, hepsini düzeltmek için: python3 scripts/code-style.py --all --apply')

        return 0

    for name in RULES:
        parts = [f'{lang} {warned[name, lang][1]} ({warned[name, lang][0]} dosya)' for lang in LANGS if (name, lang) in warned]
        if parts:
            print(f'Uyarı - {name}: {", ".join(parts)}')
    if failed:
        print(f'\n{failed} yerde zorunlu kurala uyulmuyor. Görmek için: --diff, düzeltmek için: python3 scripts/code-style.py --apply')

        return 1

    print('Zorunlu yazım kuralları uygun.')

    return 0


if __name__ == '__main__':
    sys.exit(main())
