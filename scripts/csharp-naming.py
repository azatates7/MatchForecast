#!/usr/bin/env python3
"""
C# adlandırma (docs/coding-standards.md "Kısaltılmış ad yok"): kısaltılmış değişken / parametre adları tam adıyla yazılır.
  ct  -> cancellationToken         (CancellationToken)
  cts -> cancellationTokenSource   (CancellationTokenSource)
  tz  -> timeZone                  (saat dilimi; TimeZoneInfo ya da API'ye giden saat dilimi adı)
Ayrıca CancellationToken parametresi / değişkeni cancellationToken'dan başka adla tanımlanmışsa listelenir (düzeltilmez):
izin verilen başka adlar yalnızca BackgroundService.ExecuteAsync'in stoppingToken'ı ve kullanılmayan "_".

Nasıl değiştirir: dosya basit bir C# sözcük çözümleyicisiyle (lexer) kod / yorum / metin bölümlerine ayrılır.
  - Kodda tam kelime olarak geçen ad değişir; üye erişimi (x.ct) ve @ct değişmez. $"...{tz}" gibi metin içi kod
    deliklerinde de değişir; düz metin ("...ct...") değişmez.
  - Yorumlarda yalnızca XML belge adları (<param name="ct">, <paramref name="ct" />) ve `ct` (ters tırnak) değişir.
    Başka yorum geçişleri ("tz'ye göre") elle gözden geçirilsin diye listelenir.
  - Aynı dosyada yeni ad kodda zaten geçiyorsa (adlandırılmış argüman etiketi "cancellationToken:" hariç) dosya
    "çakışma olabilir" diye işaretlenir; düzeltme yine yapılır, derleme (dotnet build) sonucu doğrular.
Migrations, bin, obj atlanır (EF migration dosyaları üretilmiş koddur).

Kullanım: python3 scripts/csharp-naming.py                       denetler, kurala uymayanları listeler ve 1 ile çıkar
          python3 scripts/csharp-naming.py --apply               hepsini düzeltir
          python3 scripts/csharp-naming.py --apply Dosya.cs ...  yalnızca verilen dosyaları düzeltir
"""
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SKIPDIR = {'bin', 'obj', 'Migrations', 'node_modules', 'dist', '.git'}
RENAMES = {'ct': 'cancellationToken', 'cts': 'cancellationTokenSource', 'tz': 'timeZone'}
ALLOWED_TOKEN_NAMES = {'cancellationToken', 'stoppingToken', '_'}
OLD = re.compile(r'(?<![\w@.])(' + '|'.join(RENAMES) + r')(?!\w)')
DOC_NAME = re.compile(r'(\bname\s*=\s*")(' + '|'.join(RENAMES) + r')(")')
TICKED = re.compile(r'`(' + '|'.join(RENAMES) + r')`')
TOKEN_DECL = re.compile(r'\bCancellationToken\s+(?!cancellationToken\b|stoppingToken\b|_\b)([A-Za-z_]\w*)\s*(?=[,)=;])')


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


def process(text):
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


def files(args):
    if args:
        yield from (os.path.abspath(a) for a in args)
        return
    for dirpath, dirnames, filenames in os.walk(os.path.join(ROOT, 'backend')):
        dirnames[:] = [d for d in dirnames if d not in SKIPDIR]
        for f in sorted(filenames):
            if f.endswith('.cs'):
                yield os.path.join(dirpath, f)


def main():
    apply = '--apply' in sys.argv
    args = [a for a in sys.argv[1:] if a != '--apply']
    bad, notes = [], []
    for path in files(args):
        rel = os.path.relpath(path, ROOT)
        with open(path, encoding='utf-8-sig') as f:
            raw = f.read()
        fixed, leftovers, clash = process(raw)
        code = ''.join(p for kind, p in segments(fixed) if kind == 'code')
        for m in TOKEN_DECL.finditer(code):
            notes.append(f'{rel}: CancellationToken "{m.group(1)}" adıyla tanımlı (cancellationToken olmalı; elle düzeltin)')
        if leftovers:
            notes.append(f'{rel}: yorumda kısaltma kaldı ({", ".join(sorted(set(leftovers)))}); elle gözden geçirin')
        if fixed == raw:
            continue
        bad.append(rel + (f'  (çakışma olabilir: {", ".join(clash)}; derleyip kontrol edin)' if clash else ''))
        if apply:
            with open(path, 'rb') as f:
                bom = f.read(3) == b'\xef\xbb\xbf'
            with open(path, 'w', encoding='utf-8-sig' if bom else 'utf-8', newline='') as f:
                f.write(fixed)
    for note in notes:
        print(note)
    if not bad:
        if not notes:
            print('C# adlandırma kurala uygun.')
        return 0 if apply or not any('elle düzeltin' in n for n in notes) else 1
    verb = 'düzeltildi' if apply else 'kısaltılmış ad var (düzeltmek için --apply)'
    for b in bad:
        print(f'{b}: {verb}')

    return 0 if apply else 1


if __name__ == '__main__':
    sys.exit(main())