package com.matchforecast.backendv2.settings;

import java.util.LinkedHashMap;
import java.util.Locale;
import java.util.Map;

/**
 * V1'in bağlantı dizelerini Spring ayarlarına çevirir; böylece iki API aynı ortam değişkenlerini kullanır.
 * Npgsql: "Host=...;Port=5432;Database=postgres;Username=...;Password=...;SSL Mode=Require" → spring.datasource.*
 * StackExchange.Redis: "host:port,password=...,ssl=True" → spring.data.redis.*
 */
public final class V1ConnectionStrings {

    private V1ConnectionStrings() {
    }

    /**
     * Npgsql bağlantı dizesini JDBC URL, kullanıcı ve şifreye çevirir.
     * Supabase pooler'ın transaction modunda (port 6543) prepared statement önbelleği kapatılır; aksi halde sorgular rastgele hata verir.
     *
     * @param connectionString V1'deki ConnectionStrings__Supabase değeri
     * @return spring.datasource.* ayarları
     */
    public static Map<String, Object> toDataSourceProperties(String connectionString) {
        Map<String, String> parts = parse(connectionString, ';', '=');
        String host = required(parts, "host", "server");
        String port = first(parts, "5432", "port");
        String database = first(parts, "postgres", "database");
        String sslMode = first(parts, "", "ssl mode", "sslmode").toLowerCase(Locale.ROOT).replace(" ", "");

        StringBuilder url = new StringBuilder("jdbc:postgresql://").append(host).append(':').append(port).append('/').append(database);
        String separator = "?";
        if (!sslMode.isEmpty()) {
            url.append(separator).append("sslmode=").append(toJdbcSslMode(sslMode));
            separator = "&";
        }

        if ("6543".equals(port)) {
            url.append(separator).append("prepareThreshold=0");
        }

        Map<String, Object> properties = new LinkedHashMap<>();
        properties.put("spring.datasource.url", url.toString());
        properties.put("spring.datasource.username", required(parts, "username", "user id", "userid", "user"));
        properties.put("spring.datasource.password", first(parts, "", "password"));

        return properties;
    }

    /**
     * StackExchange.Redis bağlantı dizesini spring.data.redis.* ayarlarına çevirir.
     * Örnek: "redis:6379" veya "host:6380,password=...,ssl=True,user=default,abortConnect=false".
     *
     * @param connectionString V1'deki Redis__ConnectionString değeri
     * @return spring.data.redis.* ayarları
     */
    public static Map<String, Object> toRedisProperties(String connectionString) {
        String[] parts = connectionString.split(",");
        String endpoint = parts[0].trim();
        int portIndex = endpoint.lastIndexOf(':');
        String host = portIndex > 0 ? endpoint.substring(0, portIndex) : endpoint;
        String port = portIndex > 0 ? endpoint.substring(portIndex + 1) : "6379";

        Map<String, String> options = new LinkedHashMap<>();
        for (int i = 1; i < parts.length; i++) {
            int index = parts[i].indexOf('=');
            if (index > 0) {
                options.put(parts[i].substring(0, index).trim().toLowerCase(Locale.ROOT), parts[i].substring(index + 1).trim());
            }
        }

        Map<String, Object> properties = new LinkedHashMap<>();
        properties.put("spring.data.redis.host", host);
        properties.put("spring.data.redis.port", port);
        String password = first(options, "", "password");
        if (!password.isEmpty()) {
            properties.put("spring.data.redis.password", password);
        }

        String user = first(options, "", "user");
        if (!user.isEmpty()) {
            properties.put("spring.data.redis.username", user);
        }

        if ("true".equalsIgnoreCase(first(options, "false", "ssl"))) {
            properties.put("spring.data.redis.ssl.enabled", "true");
        }

        return properties;
    }

    /**
     * "key=value" parçalarını küçük harfli anahtarlarla okur.
     *
     * @param text Bağlantı dizesi
     * @param pairSeparator Parça ayırıcı
     * @param valueSeparator Anahtar / değer ayırıcı
     * @return Anahtar → değer
     */
    static Map<String, String> parse(String text, char pairSeparator, char valueSeparator) {
        Map<String, String> parts = new LinkedHashMap<>();
        for (String pair : text.split(String.valueOf(pairSeparator))) {
            int index = pair.indexOf(valueSeparator);
            if (index > 0) {
                parts.put(pair.substring(0, index).trim().toLowerCase(Locale.ROOT), pair.substring(index + 1).trim());
            }
        }

        return parts;
    }

    /**
     * Npgsql SSL Mode adlarını pgjdbc karşılıklarına çevirir.
     *
     * @param sslMode Boşluksuz, küçük harfli Npgsql değeri
     * @return Pgjdbc sslmode değeri
     */
    private static String toJdbcSslMode(String sslMode) {
        return switch (sslMode) {
            case "verifyca" -> "verify-ca";
            case "verifyfull" -> "verify-full";
            default -> sslMode;
        };
    }

    /**
     * Verilen adlardan ilk dolu olanı, yoksa varsayılanı döner.
     *
     * @param parts Parçalar
     * @param defaultValue Varsayılan
     * @param names Aranacak adlar
     * @return Değer
     */
    static String first(Map<String, String> parts, String defaultValue, String... names) {
        for (String name : names) {
            String value = parts.get(name);
            if (value != null && !value.isEmpty()) {
                return value;
            }
        }

        return defaultValue;
    }

    /**
     * Verilen adlardan ilk dolu olanı döner; hiçbiri yoksa hata verir.
     *
     * @param parts Parçalar
     * @param names Aranacak adlar
     * @return Değer
     */
    private static String required(Map<String, String> parts, String... names) {
        String value = first(parts, "", names);
        if (value.isEmpty()) {
            throw new IllegalArgumentException("Connection string has no " + names[0] + ".");
        }

        return value;
    }
}