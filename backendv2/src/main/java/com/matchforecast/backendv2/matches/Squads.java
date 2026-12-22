package com.matchforecast.backendv2.matches;

import java.nio.ByteBuffer;
import java.nio.charset.CharacterCodingException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;

import com.matchforecast.backendv2.matches.ApiFootballModels.ApiFootballResponse;
import com.matchforecast.backendv2.matches.MatchDataParsers.NamedRef;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.fasterxml.jackson.annotation.JsonIgnoreProperties;

/**
 * Takım kadrosu (players/squads) ve maça özel eksikler (injuries); v1'deki ParseSquad ve ParseInjuries ile aynı kurallar.
 */
public final class Squads {

    private static final String PLAYER_PHOTO_PREFIX = "https://";

    private Squads() {
    }

    /**
     * @param errors Hata alanı
     * @param response Takımlar
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record SquadsResponse(Object errors, List<SquadEntry> response) implements ApiFootballResponse {
    }

    /**
     * @param players Oyuncular
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record SquadEntry(List<SquadMember> players) {
    }

    /**
     * @param id Oyuncu numarası
     * @param name Ad
     * @param number Forma numarası
     * @param position Mevki
     * @param photo Fotoğraf adresi
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record SquadMember(Integer id, String name, Integer number, String position, String photo) {
    }

    /**
     * @param errors Hata alanı
     * @param response Eksikler
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record InjuriesResponse(Object errors, List<InjuryEntry> response) implements ApiFootballResponse {
    }

    /**
     * @param player Oyuncu
     * @param team Takım
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record InjuryEntry(InjuredPlayer player, NamedRef team) {
    }

    /**
     * @param id Oyuncu numarası
     * @param name Ad
     * @param type "Missing Fixture" / "Questionable"
     * @param reason Gerekçe
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record InjuredPlayer(Integer id, String name, String type, String reason) {
    }

    /**
     * Maça özel eksik oyuncu; v1'deki FixtureInjury.
     *
     * @param teamId Takım
     * @param playerId Oyuncu numarası; yoksa null
     * @param player Oyuncunun adı
     * @param type "Missing Fixture" (oynamayacak) ya da "Questionable" (şüpheli)
     * @param reason API'nin İngilizce gerekçesi; yoksa null
     */
    public record FixtureInjury(int teamId, Integer playerId, String player, String type, String reason) {

        public static final String MISSING = "Missing Fixture";
        public static final String QUESTIONABLE = "Questionable";
    }

    /**
     * @param response API-Football cevabı
     * @return Kadro; numarası ya da adı olmayan oyuncu atlanır, aynı oyuncu bir kez
     */
    public static List<LineupPlayer> squad(SquadsResponse response) {
        Map<Integer, LineupPlayer> players = new LinkedHashMap<>();
        if (response == null || response.response() == null) {
            return List.of();
        }

        for (SquadEntry entry : response.response()) {
            for (SquadMember member : entry.players() == null ? List.<SquadMember>of() : entry.players()) {
                if (member.id() == null || member.name() == null || member.name().isBlank()) {
                    continue;
                }

                String photo = member.photo() != null && member.photo().toLowerCase(Locale.ROOT).startsWith(PLAYER_PHOTO_PREFIX) ? member.photo() : null;
                players.putIfAbsent(member.id(),
                    new LineupPlayer(repair(member.name()).strip(), member.number(), position(member.position()), member.id(), photo));
            }
        }

        return List.copyOf(players.values());
    }

    /**
     * @param response API-Football cevabı
     * @return Eksikler; adı ya da takımı olmayan kayıt atlanır, aynı oyuncu bir kez
     */
    public static List<FixtureInjury> injuries(InjuriesResponse response) {
        List<FixtureInjury> result = new ArrayList<>();
        if (response == null || response.response() == null) {
            return result;
        }

        for (InjuryEntry entry : response.response()) {
            InjuredPlayer player = entry.player();
            if (player == null || player.name() == null || player.name().isBlank() || entry.team() == null || entry.team().id() == null) {
                continue;
            }

            int teamId = entry.team().id();
            String name = repair(player.name()).strip();
            boolean known = result.stream().anyMatch(other -> other.teamId() == teamId
                && (player.id() != null ? player.id().equals(other.playerId()) : name.equals(other.player())));
            if (!known) {
                result.add(new FixtureInjury(teamId, player.id(), name, player.type() == null ? FixtureInjury.MISSING : player.type().strip(),
                    player.reason() == null ? null : player.reason().strip()));
            }
        }

        return result;
    }

    /**
     * @param value Mevki
     * @return Goalkeeper, Defender, Midfielder ya da Attacker; tanınmıyorsa null
     */
    public static String position(String value) {
        return switch (value == null ? "" : value.strip().toLowerCase(Locale.ROOT)) {
            case "goalkeeper" -> "Goalkeeper";
            case "defender" -> "Defender";
            case "midfielder" -> "Midfielder";
            case "attacker", "forward" -> "Attacker";
            default -> null;
        };
    }

    /**
     * API-Football'un iki kez kodladığı adı düzeltir ("MÃ¼ller" => "Müller"); v1'deki RepairMojibake.
     *
     * @param text Ad
     * @return Düzeltilmiş ad; geçerli UTF-8 çıkmazsa aynısı
     */
    static String repair(String text) {
        boolean marked = text.chars().anyMatch(c -> c == 'Ã' || c == 'Â' || c == 'Ä' || c == 'Å');
        if (!marked || text.chars().anyMatch(c -> c > 0xFF)) {
            return text;
        }

        try {
            return StandardCharsets.UTF_8.newDecoder().decode(ByteBuffer.wrap(text.getBytes(StandardCharsets.ISO_8859_1))).toString();
        } catch (CharacterCodingException ex) {
            return text;
        }
    }
}
