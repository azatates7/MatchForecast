# MatchForecast v2 (Java 17, Spring Boot). Derleme ve testler build aşamasında çalışır: testi geçmeyen kod imaja girmez.
FROM eclipse-temurin:17-jdk AS build
WORKDIR /src
# Önce yalnızca Maven tanımları: bağımlılık katmanı pom.xml değişmedikçe önbellekten gelir.
COPY .mvn .mvn
COPY mvnw pom.xml ./
RUN chmod +x mvnw && ./mvnw -B -q dependency:go-offline
COPY src src
# Küçük sunucuda (2 GB) derleme belleği sınırlı tutulur.
ENV MAVEN_OPTS="-Xmx512m"
RUN ./mvnw -B package

FROM eclipse-temurin:17-jre-alpine
WORKDIR /app
# Numara sabittir: sunucudan bağlanan klasör (./storage) bu kullanıcıya verilebilsin.
RUN addgroup -S -g 10001 app && adduser -S -u 10001 app -G app
COPY --from=build /src/target/*.jar app.jar
# Haftalık fikstür dosyasının klasörü (FixtureCalendar__Path).
RUN mkdir -p storage && chown app:app storage
USER app
EXPOSE 8080
# Heap 256 MB ile sınırlı: sunucuda Redis, RabbitMQ ve v1 ile aynı 2 GB'ı paylaşır. Gerekirse compose'da JAVA_OPTS ile değiştirilir.
ENV TZ=Europe/Istanbul
ENV JAVA_OPTS="-Xms64m -Xmx256m -XX:MaxMetaspaceSize=128m -XX:+UseSerialGC -Xss512k"
ENTRYPOINT ["sh", "-c", "exec java $JAVA_OPTS -jar app.jar"]