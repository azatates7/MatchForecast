#!/usr/bin/env bash
# React (frontend) ve Angular (frontend-angular) arasında aynı tutulması gereken dosyaları karşılaştırır.
# Fark varsa farkı yazdırır ve 1 ile çıkar (pipeline ve check.sh bunu hata sayar).
# Biçim: "react_dosyası angular_dosyası [atlanacak_baş_satır_sayısı]"; baştaki satırlar import / başlık farkı içindir.
set -uo pipefail
cd "$(dirname "$0")/.."

R=frontend/src
A=frontend-angular/src
PAIRS=(
  "$R/types.ts $A/app/core/types.ts 0"
  "$R/api.ts $A/app/core/api.ts 0"
  "$R/Absences.ts $A/app/core/absences.ts 0"
  "$R/Market.ts $A/app/core/market.ts 0"
  "$R/AdminView.ts $A/app/core/admin-view.ts 0"
  "$R/styles.css $A/styles.css 0"
  "$R/i18n/messages.ts $A/app/core/i18n/messages.ts 2"
  "$R/Home.ts $A/app/core/home.ts 2"
  "$R/Insights.ts $A/app/core/insights.ts 1"
  "$R/ShareCard.ts $A/app/core/share-card.ts 1"
  "$R/Push.ts $A/app/core/push.ts 0"
  "$R/NotifyKinds.ts $A/app/core/notify-kinds.ts 0"
  "$R/AiUsage.ts $A/app/core/ai-usage.ts 0"
  "$R/Visibility.ts $A/app/core/visibility.ts 0"
  # Statik / sunucu dosyaları (CSP ile birlikte değişir)
  "frontend/public/boot.js frontend-angular/public/boot.js 0"
  "frontend/nginx.conf frontend-angular/nginx.conf 0"
  "frontend/jobs-api.conf.template frontend-angular/jobs-api.conf.template 0"
  "frontend/security-headers.conf frontend-angular/security-headers.conf 0"
  ## şimdilik elendi #"$R/components/MatchStatus.tsx $A/app/core/match-status.ts 3"
)

failed=0
for pair in "${PAIRS[@]}"; do
  read -r react angular skip <<<"$pair"
  if ! diff -u --label "$react" --label "$angular" <(tail -n +"$((skip + 1))" "$react") <(tail -n +"$((skip + 1))" "$angular"); then
    echo "FARKLI: $react <-> $angular" >&2
    failed=1
  fi
done

if [[ "$failed" -eq 0 ]]; then echo "Paylaşılan dosyalar aynı (${#PAIRS[@]} çift)."; fi
exit "$failed"