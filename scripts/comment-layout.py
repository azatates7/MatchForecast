#!/usr/bin/env python3
"""
Yorum satır düzeni (docs/coding-standards.md "Yorum satırları"):
  1. <summary> / <remarks> etiketleri kendi satırında: "/// <summary>Metin</summary>" üç satıra, "/// <summary>Metin" ve
     "/// Metin</summary>" iki satıra ayrılır.
  2. Cümlenin devamı aynı satırda: ///, /* * */ ve art arda gelen // yorumlarında alt satıra kaymış devam satırı bir üst
     satırın sonuna eklenir. Üst satır nokta, soru ya da ünlemle bitmiyorsa devam satırıdır:
       - küçük harf, rakam ya da "(" ile başlıyorsa,
       - tırnakla ("bilgi alınamadı", 'x', “…”) başlıyor ve üst satır cümlenin ortasında bitiyorsa (küçük harf, rakam, virgül, kapanan parantez) veya
       - büyük harfle başlıyor ve üst satır uzunsa (>= 50 karakter; kısa satır başlık olabilir).
     Üst satır iki noktayla bitiyorsa yalnızca küçük harfli düz bir kelimeyle başlayan satır devamdır; noktalı virgül ya da
     virgülle bitiyorsa küçük harfle başlayan satır devamdır.
     Birleştirilmez: madde başı ("- ", "* ", "1.", "•"), etiket (<param> vb.), @ ile başlayan JSDoc etiketi, kod gibi duran
     satır ({ } [ ] ` | # = ile başlar, "x = 1;", "foo(bar)", "return x;" gibi ya da { ile biter), hizalanmış sütun (üç boşluk), "İçerik:" gibi başlık, boş
     satır; ayraç ("----") ya da dosya adıyla (".ts") biten satırdan sonraki satır.
  3. Yorumun ilk karakteri harfse büyük harftir ("// yorumlarda" -> "// Yorumlarda"; Türkçe kuralıyla i -> İ, ı -> I). Tam satır
     yorumlarda, /* */ bloklarında, madde başından ("- ") sonra ve satır sonundaki yorumlarda ("x = 1; // açıklama") uygulanır.
     Büyütülmez: ilk kelime kod gibiyse (büyük harf içerir: iOS, onSwipe; rakam ya da işaret içerir: v2:, null:, force=true,
     eslint-disable) ya da aynı dosyanın kodunda ad olarak geçiyorsa (scopes, response, export) ya da sık kod / araç kelimesiyse
     (if, null, npm, dotnet, img); satır kod gibiyse (x = 1;, foo(bar)); boşluksuz bir metin değerinde geçiyorsa ("action=wbgetentities", "ali"); iki ve daha fazla
     boşlukla girintili örnek satırıysa.
     Satır sonundaki yorum yalnızca öncesindeki kodda tırnaklar dengeliyse (yorum işareti bir metnin içinde değilse) sayılır.
Yalnızca yorum satırlarına dokunur; kod satırları aynen kalır. C# ham metni ("\"\"\"") atlanır. Migrations, bin, obj,
node_modules, dist atlanır.
Kapsam: backend (.cs) ve frontend / frontend-angular src (.ts, .tsx, .css); 3. kural ayrıca scripts (.sh, .py) ve .githooks
"#" yorumlarına uygulanır (bunlarda satır birleştirme yapılmaz). Paylaşılan React <-> Angular dosyalarında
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
SCOPES = [('backend', ('.cs',)), ('frontend/src', ('.ts', '.tsx', '.css')), ('frontend-angular/src', ('.ts', '.css')),
          ('scripts', ('.sh', '.py')), ('.githooks', ('',))]
HASH_EXTS = ('.sh', '.py')
# Kodda sık geçen ama dosyada ad olarak geçmeyebilecek kelimeler (araç, anahtar kelime, birim): yorum bunlarla başlıyorsa büyütülmez.
CODE_WORDS = {'if', 'else', 'for', 'foreach', 'while', 'return', 'var', 'let', 'const', 'null', 'undefined', 'true', 'false', 'new', 'this',
              'await', 'async', 'import', 'export', 'function', 'typeof', 'void', 'int', 'string', 'bool', 'id', 'url', 'npm', 'npx',
              'git', 'dotnet', 'docker', 'python', 'python3', 'bash', 'curl', 'sudo', 'echo', 'http', 'https', 'www', 'eslint',
              'prettier', 'ts', 'tsc', 'ng', 'vite', 'json', 'yaml', 'css', 'html', 'px', 'rem', 'em', 'vh', 'vw', 'nginx', 'redis',
              'img', 'reep'}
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


def is_hash(path):
    return path.endswith(HASH_EXTS) or os.sep + '.githooks' + os.sep in path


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


def main():
    apply = '--apply' in sys.argv
    args = [a for a in sys.argv[1:] if a != '--apply']
    bad = []
    for path in files(args):
        with open(path, encoding='utf-8-sig' if path.endswith('.cs') else 'utf-8') as f:
            raw = f.read()
        hash_style = is_hash(path)
        fixed = capitalize(raw if hash_style else process(raw), hash_style)
        if fixed == raw:
            continue
        if code_only(fixed, hash_style) != code_only(raw, hash_style):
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