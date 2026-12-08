#!/usr/bin/env bash
# SonarCloud analizi: begin → derleme + testler (kapsama: OpenCover) → end. Yerelde ve pipeline'da aynı komut.
#   export SONAR_TOKEN=...            # SonarCloud → My Account → Security; repoya / sohbete yazılmaz
#   ./scripts/sonar.sh
# Organizasyon ve proje anahtarı ortamdan değiştirilebilir (SONAR_ORGANIZATION, SONAR_PROJECT_KEY).
# Ön koşul: SonarCloud'da Administration → Analysis Method → Automatic Analysis kapalı (açıkken CI analizi reddedilir).
# Sonuç birkaç dakika içinde https://sonarcloud.io/project/overview?id=<proje anahtarı> adresinde görünür.
set -euo pipefail
cd "$(dirname "$0")/.."

: "${SONAR_TOKEN:?SONAR_TOKEN ortam değişkeni gerekli (export SONAR_TOKEN=...)}"
org="${SONAR_ORGANIZATION:-azatates7}"
key="${SONAR_PROJECT_KEY:-azatates7_MatchForecast}"

dotnet tool update --global dotnet-sonarscanner >/dev/null
export PATH="$PATH:$HOME/.dotnet/tools"
rm -rf backend/MatchForecast.Tests/TestResults   # eski kapsama raporları karışmasın

# Frontend kaynakları da taranır (TypeScript, CSS); bağımlılıklar, derleme çıktıları ve migration'lar hariç.
dotnet sonarscanner begin \
  /o:"$org" /k:"$key" \
  /d:sonar.host.url="https://sonarcloud.io" /d:sonar.token="$SONAR_TOKEN" \
  /d:sonar.cs.opencover.reportsPaths="**/TestResults/**/coverage.opencover.xml" \
  /d:sonar.exclusions="**/Migrations/**,**/node_modules/**,**/dist/**,**/.angular/**,**/bin/**,**/obj/**,**/public/icons/**" \
  /d:sonar.coverage.exclusions="**/Migrations/**,**/Program.cs,frontend/**,frontend-angular/**"
dotnet build MatchForecast.slnx -c Release --no-incremental
dotnet test backend/MatchForecast.Tests/MatchForecast.Tests.csproj -c Release --no-build \
  --collect:"XPlat Code Coverage" -- DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Format=opencover
dotnet sonarscanner end /d:sonar.token="$SONAR_TOKEN"