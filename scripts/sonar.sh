#!/usr/bin/env bash
# SonarCloud analizi: begin => derleme + testler (kapsama: OpenCover) => end. Yerelde ve pipeline'da aynı komut.
#   export SONAR_TOKEN=...            # SonarCloud => My Account => Security; repoya / sohbete yazılmaz
#   ./scripts/sonar.sh
# Organizasyon ve proje anahtarı ortamdan değiştirilebilir (SONAR_ORGANIZATION, SONAR_PROJECT_KEY).
# Ön koşul: SonarCloud'da Administration => Analysis Method => Automatic Analysis kapalı (açıkken CI analizi reddedilir).
# Sonuç birkaç dakika içinde https://sonarcloud.io/project/overview?id=<proje anahtarı> adresinde görünür.
set -euo pipefail
cd "$(dirname "$0")/.."

: "${SONAR_TOKEN:?SONAR_TOKEN ortam değişkeni gerekli (export SONAR_TOKEN=...)}"
org="${SONAR_ORGANIZATION:-azatates7}"
key="${SONAR_PROJECT_KEY:-azatates7_MatchForecast}"

dotnet tool update --global dotnet-sonarscanner >/dev/null
export PATH="$PATH:$HOME/.dotnet/tools"
rm -rf backend/MatchForecast.Tests/TestResults   # Eski kapsama raporları karışmasın

# Frontend (TypeScript / CSS) varsayılan olarak taranmaz: JS/TS analizi için tarayıcı ayrıca ~1 GB'lık bir Node.js süreci
# Açar; 2 GB'lık sunucuda (canlı konteynerlerle birlikte) bellek bitiyor ve analiz 5 dakika bekleyip düşüyor.
# Belleği yeterli bir makinede frontend'i de taramak için: SONAR_FRONTEND=1 ./scripts/sonar.sh
# Not: her analiz öncekinin yerine geçer; frontend'li ve frontend'siz analiz karıştırılırsa TS bulguları gidip gelir.
exclusions="**/Migrations/**,**/node_modules/**,**/dist/**,**/.angular/**,**/bin/**,**/obj/**,**/public/icons/**"
if [[ "${SONAR_FRONTEND:-0}" != "1" ]]; then
  exclusions="$exclusions,frontend/**,frontend-angular/**"
fi

dotnet sonarscanner begin \
  /o:"$org" /k:"$key" \
  /d:sonar.host.url="https://sonarcloud.io" /d:sonar.token="$SONAR_TOKEN" \
  /d:sonar.cs.opencover.reportsPaths="**/TestResults/**/coverage.opencover.xml" \
  /d:sonar.exclusions="$exclusions" \
  /d:sonar.coverage.exclusions="**/Migrations/**,**/Program.cs,frontend/**,frontend-angular/**"
dotnet build MatchForecast.slnx -c Release --no-incremental
dotnet test backend/MatchForecast.Tests/MatchForecast.Tests.csproj -c Release --no-build \
  --collect:"XPlat Code Coverage" -- DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Format=opencover
dotnet sonarscanner end /d:sonar.token="$SONAR_TOKEN"