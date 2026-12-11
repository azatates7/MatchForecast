#!/usr/bin/env bash
# Push etmeden önce yerelde: pipeline'ın yaptığı kontrollerin hepsi. İlk hatada durur.
#   ./scripts/check.sh            # hepsi
#   ./scripts/check.sh frontend   # yalnızca frontend (paylaşılan dosyalar + React + Angular)
# İsteğe bağlı: her push'tan önce otomatik çalışsın diye (bir kez):  git config core.hooksPath .githooks
set -euo pipefail
cd "$(dirname "$0")/.."
only="${1:-all}"

step() { printf '\n\033[1;34m== %s\033[0m\n' "$1"; }

step "Paylaşılan dosyalar (React <-> Angular)"
bash scripts/check-shared.sh
python3 scripts/question-spacing.py   # soru işaretinden önce boşluk (yorumlar ve arayüz metinleri) #Kontrol sonrası devreye alınmalı
###python3 scripts/csharp-layout.py      # C# if / else / return satır düzeni (düzeltmek için --apply) #Kontrol sonrası devreye alınmalı

step "React: tsc + vite build"
(cd frontend && npm ci --ignore-scripts --no-audit --no-fund && npm run build)

step "Angular: ng build + birim testleri"
(cd frontend-angular && npm ci --ignore-scripts --no-audit --no-fund && npm run build && npm test -- --watch=false)

if [[ "$only" != "frontend" ]]; then
  step "Backend: dotnet test (eksik migration kontrolü dahil)"
  dotnet test backend/MatchForecast.Tests/MatchForecast.Tests.csproj -c Release
fi

printf '\n\033[1;32mTüm kontroller geçti.\033[0m\n'