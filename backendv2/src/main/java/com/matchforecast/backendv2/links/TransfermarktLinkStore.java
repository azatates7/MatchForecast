package com.matchforecast.backendv2.links;

import java.time.OffsetDateTime;
import java.util.List;
import java.util.Optional;

import com.matchforecast.backendv2.links.TransfermarktLinks.Candidate;
import com.matchforecast.backendv2.matches.MatchProvider;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Component;

/**
 * API-Football => Transfermarkt eşleştirmeleri (transfermarkt_links; v1'in içe aktarma işi doldurur). Tek indeksli okumalar yapılır.
 */
@Component
public class TransfermarktLinkStore {

    private final JdbcClient jdbc;

    /**
     * @param transfermarktId Transfermarkt numarası
     * @param name Transfermarkt'taki ad (boş olabilir)
     */
    public record Link(int transfermarktId, String name) {
    }

    /**
     * Eşleştirme sayıları; v1'deki TransfermarktLinkStatus.
     *
     * @param teams Kulüp (farklı Transfermarkt numarası)
     * @param players Oyuncu
     * @param importedAt Son içe aktarma; hiç yoksa null
     */
    public record Status(int teams, int players, OffsetDateTime importedAt) {
    }

    /**
     * @param jdbc JDBC istemcisi
     */
    public TransfermarktLinkStore(JdbcClient jdbc) {
        this.jdbc = jdbc;
    }

    /**
     * @param kind team / player
     * @param apiFootballId API-Football numarası
     * @return Eşleşme; yoksa boş
     */
    public Optional<Link> find(String kind, int apiFootballId) {
        return jdbc.sql("select transfermarkt_id, name from matchforecast.transfermarkt_links where kind = :kind and api_football_id = :id limit 1")
            .param("kind", kind)
            .param("id", apiFootballId)
            .query((rs, row) -> new Link(rs.getInt(1), rs.getString(2)))
            .optional();
    }

    /**
     * Ada göre kulüp: önce düz ad anahtarı, bulunamazsa Almanca yazımı ("München" => "muenchen").
     *
     * @param name Kulüp adı
     * @return Eşleşme; yoksa boş
     */
    public Optional<Link> findTeamByName(String name) {
        for (String key : TransfermarktLinks.nameKeys(name)) {
            Optional<Link> found = findTeamByKey(key);
            if (found.isPresent()) {
                return found;
            }
        }

        return Optional.empty();
    }

    /**
     * Ad anahtarı eşit ya da onunla başlayan kulüpler (indeksli LIKE 'key %'); seçim pickTeam'de.
     * Tam eşleşen önce, sonra Transfermarkt numarası küçükten büyüğe sıralanıp 200 ile sınırlanır: aranan kulüpler listede kalır ve sonuç her seferinde aynı olur.
     *
     * @param key Ad anahtarı (yalnızca harf, rakam ve boşluk: LIKE'ta özel karakter yok)
     * @return Eşleşme; yoksa boş
     */
    private Optional<Link> findTeamByKey(String key) {
        if (key.length() < 3) {
            return Optional.empty();
        }

        List<Object[]> rows = jdbc.sql("""
                select name_key, transfermarkt_id, name from matchforecast.transfermarkt_links
                where kind = 'team' and (name_key = :key or name_key like :prefix)
                order by (name_key = :key) desc, transfermarkt_id
                limit 200
                """)
            .param("key", key)
            .param("prefix", key + " %")
            .query((rs, row) -> new Object[] {rs.getString(1), rs.getInt(2), rs.getString(3)})
            .list();
        Integer id = TransfermarktLinks.pickTeam(rows.stream().map(r -> new Candidate((String) r[0], (Integer) r[1])).toList(), key);

        return id == null ? Optional.empty()
            : rows.stream().filter(r -> id.equals(r[1])).findFirst().map(r -> new Link(id, (String) r[2]));
    }

    /**
     * @return Eşleştirme sayıları ve son içe aktarma zamanı
     */
    public Status status() {
        return jdbc.sql("""
                select (select count(distinct transfermarkt_id) from matchforecast.transfermarkt_links where kind = 'team'),
                       (select count(*) from matchforecast.transfermarkt_links where kind = 'player'),
                       (select max(imported_at) from matchforecast.transfermarkt_links)
                """)
            .query((rs, row) -> {
                OffsetDateTime importedAt = rs.getObject(3, OffsetDateTime.class);

                return new Status(rs.getInt(1), rs.getInt(2),
                    importedAt == null ? null : importedAt.atZoneSameInstant(MatchProvider.ISTANBUL).toOffsetDateTime());
            })
            .single();
    }
}