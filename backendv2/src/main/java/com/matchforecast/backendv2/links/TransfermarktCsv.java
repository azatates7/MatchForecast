package com.matchforecast.backendv2.links;

import java.io.IOException;
import java.io.PushbackReader;
import java.io.Reader;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

/**
 * Reep CSV'lerinden Transfermarkt eşleştirme satırları; v1'deki TransfermarktImportJob.Parse ile aynı kurallar.
 * - Kulüp: Transfermarkt numarası olan hepsi; API-Football numarası yoksa 0 (adla bulunabilsin diye).
 *   Aynı satırdaki ad biçimli kimlikler ("bayern-muenchen", "Bayern") ek ad anahtarı olarak ayrı satırlara yazılır (numara yalnızca ilk satırda).
 * - Oyuncu: yalnızca "player" türünde ve iki numarası da olanlar.
 * - Aynı API-Football numarası birden fazla geçerse ilki alınır.
 */
final class TransfermarktCsv {

    private static final int MAX_NAME_LENGTH = 200;
    private static final int MIN_KEY_LENGTH = 3;
    private static final List<String> ALIAS_COLUMNS = List.of("key_kicker", "key_worldfootball", "key_capology", "key_clubelo");

    private TransfermarktCsv() {
    }

    /**
     * @param kind team / player
     * @param apiFootballId API-Football numarası; bilinmiyorsa 0
     * @param transfermarktId Transfermarkt numarası
     * @param name Ad
     * @param nameKey Adın arama anahtarı (oyuncuda boş)
     */
    record Row(String kind, int apiFootballId, int transfermarktId, String name, String nameKey) {
    }

    /**
     * @param source CSV (akış olarak okunur)
     * @param kind team / player
     * @return Satırlar; gerekli sütunlar yoksa boş
     * @throws IOException Okunamazsa
     */
    static List<Row> parse(Reader source, String kind) throws IOException {
        PushbackReader reader = new PushbackReader(source, 1);
        List<String> header = nextRecord(reader);
        if (header == null) {
            return List.of();
        }

        header = header.stream().map(column -> column.strip().replace("\uFEFF", "")).toList();
        int apiColumn = header.indexOf("key_api_football");
        int transfermarktColumn = header.indexOf("key_transfermarkt");
        int nameColumn = header.indexOf("name");
        int typeColumn = header.indexOf("type");
        List<Integer> aliasColumns = ALIAS_COLUMNS.stream().map(header::indexOf).filter(index -> index >= 0).toList();
        if (apiColumn < 0 || transfermarktColumn < 0) {
            return List.of();
        }

        boolean team = TransfermarktLinks.TEAM.equals(kind);
        Set<Integer> seen = new HashSet<>();
        List<Row> rows = new ArrayList<>();
        for (List<String> record = nextRecord(reader); record != null; record = nextRecord(reader)) {
            if (!team && typeColumn >= 0 && !"player".equalsIgnoreCase(column(record, typeColumn))) {
                continue;
            }

            int transfermarktId = positive(column(record, transfermarktColumn));
            int apiId = positive(column(record, apiColumn));
            // Oyuncu yalnızca numarasıyla bulunur; numarasız oyuncu işe yaramaz.
            if (transfermarktId == 0 || (apiId == 0 ? !team : !seen.add(apiId))) {
                continue;
            }

            String name = column(record, nameColumn);
            name = name.length() > MAX_NAME_LENGTH ? name.substring(0, MAX_NAME_LENGTH) : name;
            if (!team) {
                rows.add(new Row(kind, apiId, transfermarktId, name, ""));
                continue;
            }

            List<String> keys = new ArrayList<>(List.of(TransfermarktLinks.nameKey(name)));
            for (int aliasColumn : aliasColumns) {
                String alias = column(record, aliasColumn);
                // Sayısal kimlikler (kicker'da bazen numara) ad değildir.
                if (alias.isEmpty() || alias.matches("[0-9]+")) {
                    continue;
                }

                String key = TransfermarktLinks.nameKey(alias);
                if (key.length() >= MIN_KEY_LENGTH && !keys.contains(key)) {
                    keys.add(key);
                }
            }

            for (int i = 0; i < keys.size(); i++) {
                rows.add(new Row(kind, i == 0 ? apiId : 0, transfermarktId, name, keys.get(i)));
            }
        }

        return rows;
    }

    /**
     * RFC 4180: tırnaklı alanda virgül, satır sonu ve "" (kaçışlı tırnak) desteklenir.
     *
     * @param reader CSV
     * @return Sıradaki kayıt; dosya bittiyse null
     * @throws IOException Okunamazsa
     */
    static List<String> nextRecord(PushbackReader reader) throws IOException {
        List<String> record = new ArrayList<>();
        StringBuilder field = new StringBuilder();
        boolean quoted = false;
        boolean any = false;
        for (int c = reader.read(); c != -1; c = reader.read()) {
            any = true;
            if (quoted) {
                if (c != '"') {
                    field.append((char) c);
                    continue;
                }

                int next = reader.read();
                if (next == '"') {
                    field.append('"');
                } else {
                    quoted = false;
                    if (next != -1) {
                        reader.unread(next);
                    }
                }
            } else if (c == '"') {
                quoted = true;
            } else if (c == ',') {
                record.add(field.toString());
                field.setLength(0);
            } else if (c == '\n') {
                record.add(field.toString());

                return record;
            } else if (c != '\r') {
                field.append((char) c);
            }
        }

        if (!any) {
            return null;
        }

        record.add(field.toString());

        return record;
    }

    private static String column(List<String> record, int index) {
        return index >= 0 && index < record.size() ? record.get(index).strip() : "";
    }

    // Yalnızca rakam; geçersizse 0.
    private static int positive(String value) {
        if (!value.matches("[0-9]{1,18}")) {
            return 0;
        }

        long number = Long.parseLong(value);

        return number > Integer.MAX_VALUE ? 0 : (int) number;
    }
}
