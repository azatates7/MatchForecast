package com.matchforecast.backendv2.links;

import java.io.IOException;
import java.io.InputStream;
import java.io.UncheckedIOException;
import java.util.List;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.matchforecast.backendv2.forecasts.SquadValues;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.stereotype.Component;
import tools.jackson.databind.json.JsonMapper;

/**
 * Elle girilen Transfermarkt karşılıkları (manual-names.json; v1'deki ManualNames.FindTeam).
 * - teams: Transfermarkt'ta adı farklı ya da eşleştirmede olmayan kulüp ("Amed" => "Amed SK", 12382); veritabanındaki eşleştirmeden önce bakılır.
 * Adlar SquadValues.normalize ile karşılaştırılır. Dosya v1'deki Data/manual-names.json'un kopyasıdır; birlikte güncellenir.
 */
@Component
public class ManualLinks {

    private final List<Team> teams;

    /**
     * @param names Kulübün bilinen adları
     * @param apiFootballId API-Football numarası; yoksa null
     * @param transfermarktId Transfermarkt numarası
     * @param transfermarktName Transfermarkt'taki ad
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Team(List<String> names, Integer apiFootballId, int transfermarktId, String transfermarktName) {
    }

    @JsonIgnoreProperties(ignoreUnknown = true)
    private record FileRoot(List<Team> teams) {
    }

    /**
     * @param json JSON eşleyici
     */
    @Autowired
    public ManualLinks(JsonMapper json) {
        try (InputStream stream = ManualLinks.class.getResourceAsStream("/manual-names.json")) {
            if (stream == null) {
                throw new IllegalStateException("manual-names.json resource not found.");
            }

            FileRoot root = json.readValue(stream, FileRoot.class);
            this.teams = root.teams() == null ? List.of() : root.teams();
        } catch (IOException ex) {
            throw new UncheckedIOException(ex);
        }
    }

    /**
     * Dosya yerine verilen kayıtlarla (testler).
     *
     * @param teams Kulüpler
     */
    public ManualLinks(List<Team> teams) {
        this.teams = teams;
    }

    /**
     * @param apiFootballId API-Football kulüp numarası (0: bilinmiyor)
     * @param name Ekrandaki kulüp adı
     * @return Eşleşen kayıt (önce numarayla, sonra adlardan biriyle); yoksa null
     */
    public Team findTeam(int apiFootballId, String name) {
        if (apiFootballId > 0) {
            for (Team team : teams) {
                if (team.apiFootballId() != null && team.apiFootballId() == apiFootballId) {
                    return team;
                }
            }
        }

        if (name == null || name.isBlank()) {
            return null;
        }

        String key = SquadValues.normalize(name);

        return teams.stream()
            .filter(team -> team.names() != null && team.names().stream().anyMatch(n -> SquadValues.normalize(n).equals(key)))
            .findFirst()
            .orElse(null);
    }
}