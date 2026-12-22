#!/usr/bin/env bash
# Push etmeden önce yerelde: pipeline'ın yaptığı kontrollerin hepsi. İlk hatada durur.
#   ./scripts/check.sh            # Hepsi
#   ./scripts/check.sh frontend   # Yalnızca frontend (paylaşılan dosyalar + React + Angular)
# İsteğe bağlı: her push'tan önce otomatik çalışsın diye (bir kez):  git config core.hooksPath .githooks
set -euo pipefail
cd "$(dirname "$0")/.."
only="${1:-all}"

step() { printf '\n\033[1;34m== %s\033[0m\n' "$1"; }

step "Paylaşılan dosyalar (React <-> Angular)"
bash scripts/check-shared.sh
# Yazım kuralları (Java, .NET, React, Angular, Python): zorunlu olanlarda durur, eski kodu çevrilmemiş olanları yalnızca sayar (düzeltmek için --apply)
python3 scripts/code-style.py

step "nginx yapılandırması (nginx -t)"
# Bozuk nginx.conf'ta web konteyneri hiç açılmaz ve site Cloudflare'de 502 verir. "api" ve "api-v2" compose ağında çözülür; burada
# Yerel adrese yönlendirilir. Docker yoksa adım atlanır.
if command -v docker >/dev/null 2>&1; then
  for app in frontend frontend-angular; do
    docker run --rm --add-host api:127.0.0.1 \
      -v "$PWD/$app/nginx.conf:/etc/nginx/conf.d/default.conf:ro" \
      -v "$PWD/$app/security-headers.conf:/etc/nginx/security-headers.conf:ro" \
      -v "$PWD/$app/share-api.conf:/etc/nginx/share-api.conf:ro" \
      -v "$PWD/$app/jobs-api.conf.template:/etc/nginx/templates/jobs-api.conf.template:ro" -e JOBS_PANEL_API=v1 \
      nginx:alpine nginx -t -q && echo "$app/nginx.conf: geçerli"
  done
else
  echo "docker yok, atlandı"
fi

step "React: tsc + vite build"
(cd frontend && npm ci --ignore-scripts --no-audit --no-fund && npm run build)

step "Angular: ng build + birim testleri"
(cd frontend-angular && npm ci --ignore-scripts --no-audit --no-fund && npm run build && npm test -- --watch=false)

if [[ "$only" != "frontend" ]]; then
  step "Backend: dotnet test (eksik migration kontrolü dahil)"
  dotnet test backend/MatchForecast.Tests/MatchForecast.Tests.csproj -c Release
fi

printf '\n\033[1;32mTüm kontroller geçti.\033[0m\n'