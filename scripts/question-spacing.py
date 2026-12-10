#!/usr/bin/env python3
"""
Arayüz metinlerinde ve yorumlarda soru işaretinden önce boşluk kuralı ("neden favori ?").
Taranan yerler: kod yorumları (// /// /* * <!-- #), messages.ts metinleri, HTML metin düğümleri, C# metin sabitleri ve
.md / .json / .properties / .yml dosyaları (md'de kod blokları, satır içi kod ve adresler hariç).
Koda dokunmaz: ?. ?? ?: ve nullable tipler (string?, int?, TimeProvider? ...) atlanır.
Kullanım: python3 scripts/question-spacing.py          denetler, kurala uymayan varsa 1 ile çıkar
          python3 scripts/question-spacing.py --apply  düzeltir
"""
import os,re,sys
ROOT=os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SKIPDIR={'node_modules','bin','obj','dist','.git','Migrations','.angular','coverage','wwwroot'}
EXT={'.cs','.ts','.tsx','.html','.css','.md','.json','.properties','.yml','.yaml','.sh','.xml','.csproj','.props','.conf','.sql','.env','.example'}
TYPES={'string','int','bool','double','long','decimal','float','object','byte','short','char','uint','ulong','DateTime','DateOnly','TimeSpan','Guid','DateTimeOffset','JsonElement','TimeProvider','T','number','boolean'}
# letter/digit/closing ) or ' or " before '?' and followed by space, end, quote, ) or </ etc.
pat=re.compile(r"(?<=[\wçğıöşüÇĞİÖŞÜâîû\)»”'\"’…])\?(?=$|[\s'\"`)<,.;:*»”]|\s)")
def ok_word(line,i):
    m=re.search(r"([\wçğıöşüÇĞİÖŞÜ]+)$",line[:i])
    w=m.group(1) if m else ''
    if w in TYPES: return False
    # PascalCase / camelCase identifiers with ? (nullable) in comments: skip if has inner capital or looks like code
    if re.match(r'^[A-Z][a-z]+[A-Z]',w) or re.match(r'^[a-z]+[A-Z]',w): return False
    return True
changes={}
def process_text(path,text):
    out=[];n=0
    ext=os.path.splitext(path)[1]
    in_fence=False
    for line in text.split('\n'):
        if ext=='.md' and line.strip().startswith('```'):
            in_fence=not in_fence; out.append(line); continue
        if ext=='.md' and in_fence: out.append(line); continue
        # determine editable spans
        spans=[]
        s=line.lstrip()
        if ext=='.md':
            # exclude inline code and urls
            spans=[(0,len(line))]
            excl=[m.span() for m in re.finditer(r'`[^`]*`|https?://\S+|\]\([^)]*\)',line)]
        else:
            excl=[]
            # comments
            ci=None
            for mk in ['///','//']:
                k=line.find(mk)
                if k!=-1 and (ci is None or k<ci):
                    # avoid // inside strings like http://
                    if not re.search(r'https?:$',line[:k]): ci=k
            if s.startswith('*') or s.startswith('/*') or s.startswith('<!--') or s.startswith('#') and ext in {'.yml','.yaml','.sh','.properties','.conf','.env','.example'}:
                spans=[(0,len(line))]
            elif ci is not None:
                spans=[(ci,len(line))]
            if ext in {'.html'} and '<!--' in line: spans=[(line.find('<!--'),len(line))]
            # string literals in messages.ts and similar UI text files
            if os.path.basename(path)=='messages.ts' or ext in {'.html'} :
                for m in re.finditer(r"'([^'\\]|\\.)*'",line) if ext!='.html' else []:
                    spans.append(m.span())
                if ext=='.html' and not line.lstrip().startswith(('@','}')):
                    # text nodes between > and <
                    for m in re.finditer(r'>([^<>{}]*)<',line): spans.append(m.span(1))
            if path.endswith('.cs'):
                # C# user-facing strings: Lang.T("...","...") and Problem detail strings
                for m in re.finditer(r'"([^"\\]|\\.)*"',line):
                    seg=line[m.start():m.end()]
                    if re.search(r'[a-zçğıöşü]\?(\"|\s)',seg) and ' ' in seg: spans.append(m.span())
            excl=[m.span() for m in re.finditer(r'https?://\S+|`[^`]*`',line)]
        new=list(line); 
        for (a,b) in spans:
            for m in pat.finditer(line,a,b):
                i=m.start()
                if any(x<=i<y for x,y in excl): continue
                if i>0 and line[i-1]==' ': continue
                if line[i+1:i+2] in ('?','.') : continue
                if line[i-1:i] in ('?',): continue
                if not ok_word(line,i): continue
                # skip code-ish: preceded by ) and followed by ' ' then identifier with '.' => ternary? only in comments, allow
                new[i]=' ?'; n+=1
        out.append(''.join(new))
    return '\n'.join(out),n
total=0;files=[]
for root,ds,fs in os.walk(ROOT):
    ds[:]=[d for d in ds if d not in SKIPDIR]
    for f in fs:
        p=os.path.join(root,f)
        if os.path.splitext(f)[1] not in EXT and f not in ('.env.example','.editorconfig'): continue
        if f in ('package-lock.json',): continue
        t=open(p,encoding='utf-8',errors='ignore').read()
        nt,n=process_text(p,t)
        if n:
            files.append((p,n)); total+=n
            if '--apply' in sys.argv: open(p,'w',encoding='utf-8').write(nt)
for p,n in sorted(files): print(f"{n:3} {os.path.relpath(p, ROOT)}")
if '--apply' in sys.argv:
    print(f"{total} soru işaretinin önüne boşluk eklendi ({len(files)} dosya).")
elif total:
    print(f"{total} soru işaretinin önünde boşluk yok ({len(files)} dosya). Düzeltmek için: python3 scripts/question-spacing.py --apply")
    sys.exit(1)
else:
    print("Soru işaretleri kurala uygun.")