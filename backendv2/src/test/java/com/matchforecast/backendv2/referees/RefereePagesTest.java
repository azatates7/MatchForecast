package com.matchforecast.backendv2.referees;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.LocalDateTime;
import java.time.OffsetDateTime;
import java.util.List;
import java.util.Map;

import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.RefereeInfo;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.junit.jupiter.api.Test;
import tools.jackson.core.type.TypeReference;
import tools.jackson.databind.json.JsonMapper;

/**
 * Türkiye lig ve kupa maçlarının hakemleri TFF'nin sayfasından (v1'deki RefereePagesTests).
 */
class RefereePagesTest {

    private static final String PAGE = """
        <div class="col-md-1 haftaninMaclariMaclarTarih"><center><asp:Label>
        08.03.2026
        </asp:Label><span style="font-size: 9.5pt">20:00</span></center></div>
        <a id="x_hypEvSahibi" href="#" style="color:Black;">FENERBAH&#199;E A.Ş.</a><a id="x_mac" href="#">2-1</a><a id="x_hypMisafir" href="#">SAMSUNSPOR A.Ş.</a>
        <a id="x_hakem" href="#">(H) OĞUZHAN  ÇAKIR</a>
        <a id="x_hakem" href="#">(Y) CANDAŞ ELBİL</a>
        <a id="x_hakem" href="#">(D) BATUHAN KOLAK</a>
        <a id="x_hakem" href="#">(V) SARPER BARIŞ SAKA</a>
        <a id="x_hakem" href="#">(A) IŞIL İNCE</a>
        <a id="x_hakem" href="#">(G) HALİS ÖZKAHYA</a>
        <div class="col-md-1 haftaninMaclariMaclarTarih"><center><asp:Label>
        08.03.2026
        </asp:Label><span style="font-size: 9.5pt">15:30</span></center></div>
        <a id="x_hypEvSahibi" href="#" style="color:Black;">ADANASPOR A.Ş.</a><a id="x_mac" href="#">2-1</a><a id="x_hypMisafir" href="#">ANKARA DEMİRSPOR</a>
        <a id="x_hakem" href="#">(H) EMRE KÜÇÜK</a>
        <div class="col-md-1 haftaninMaclariMaclarTarih"><center><asp:Label>
        08.03.2026
        </asp:Label><span style="font-size: 9.5pt">15:30</span></center></div>
        <a id="x_hypEvSahibi" href="#" style="color:Black;">MUĞLASPOR KULÜBÜ</a><a id="x_mac" href="#">2-1</a><a id="x_hypMisafir" href="#">ADANA 01 FUTBOL KULÜBÜ SK</a>
        <a id="x_hakem" href="#">(H) RAŞİT YORGANCILAR</a>
        <div class="col-md-1 haftaninMaclariMaclarTarih"><center><asp:Label>
        08.03.2026
        </asp:Label><span style="font-size: 9.5pt">18:00</span></center></div>
        <a id="x_hypEvSahibi" href="#" style="color:Black;">ERZİNCAN FUTBOL YATIRIMLARI A.Ş.</a><a id="x_mac" href="#">2-1</a><a id="x_hypMisafir" href="#">MARDİN 1969 SPOR</a>
        <a id="x_hakem" href="#">(H) MURAT KASAP</a>
        <div class="col-md-1 haftaninMaclariMaclarTarih"><center><asp:Label>
        08.03.2026
        </asp:Label><span style="font-size: 9.5pt"></span></center></div>
        <a id="x_hypEvSahibi" href="#" style="color:Black;">KCT 1461 TRABZON FK</a><a id="x_mac" href="#">2-1</a><a id="x_hypMisafir" href="#">YENİ MALATYASPOR</a>
        
        """;

    private static final RefereePages.Officials CAKIR = new RefereePages.Officials("Oğuzhan Çakır", "Sarper Barış Saka", "Işıl İnce");

    private static MatchSummary match(int id, String home, String away, String time, String league) {
        return new MatchSummary(id, OffsetDateTime.parse("2026-03-08T" + time + ":00+03:00"), league, "Turkey", home, away, "NS", null, null, null, null, null,
            1, 2, null, null, null, null, null, 203, 2025, null);
    }

    @Test
    void readsRefereeVarAndAvarAndSkipsUnassignedMatches() {
        List<RefereePages.Listing> listings = RefereePages.parse(PAGE);

        assertThat(listings).hasSize(4);
        assertThat(listings.get(0)).isEqualTo(new RefereePages.Listing(LocalDateTime.of(2026, 3, 8, 20, 0), "FENERBAHÇE A.Ş.", "SAMSUNSPOR A.Ş.", CAKIR));
        assertThat(listings.get(1).officials()).isEqualTo(new RefereePages.Officials("Emre Küçük", null, null));
        assertThat(RefereePages.parse("<html>bakım</html>")).isEmpty();
    }

    @Test
    void prefersBothTeamsAndUsesEachRowOnce() {
        Map<Integer, RefereePages.Officials> officials = RefereePages.match(RefereePages.parse(PAGE), List.of(
            match(1, "Fenerbahçe", "Samsunspor", "20:00", "Süper Lig"),
            match(2, "Adanaspor", "Ankara Demirspor", "15:30", "2. Lig"),
            match(3, "Muğlaspor", "Adana 01 FK", "15:30", "2. Lig"),
            match(4, "24Erzincanspor", "Mardin BB", "18:00", "2. Lig"),
            // Altyapı maçı ve sayfada olmayan maç eşleşmez.
            match(5, "Fenerbahçe U19", "Samsunspor U19", "20:00", "U19 Süper Lig"),
            match(6, "Samsunspor", "Göztepe", "16:00", "Süper Lig")));

        assertThat(officials).hasSize(4);
        assertThat(List.of(1, 2, 3, 4)).extracting(id -> officials.get(id).referee())
            .containsExactly("Oğuzhan Çakır", "Emre Küçük", "Raşit Yorgancılar", "Murat Kasap");
    }

    // Aynı hakemin istatistikleri kalır; araştırma başkasını bulduysa atılır.
    @Test
    void keepsStatisticsOnlyOfTheSameReferee() {
        RefereePages.Officials officials = new RefereePages.Officials("Oğuzhan Çakır", "Sarper Barış Saka", null);

        RefereeInfo same = RefereePages.withOfficials(report("O. Çakır"), officials).referee();
        RefereeInfo other = RefereePages.withOfficials(report("Halil Umut Meler"), officials).referee();

        assertThat(same).isEqualTo(new RefereeInfo("Oğuzhan Çakır", 10, 4.5, null, null, null, null, null, "Sarper Barış Saka", "Işıl İnce", null, null, "tr"));
        assertThat(other).isEqualTo(new RefereeInfo("Oğuzhan Çakır", null, null, null, null, null, null, null, "Sarper Barış Saka", null, null, null, "tr"));
        assertThat(RefereePages.withOfficials(report("O. Çakır"), null)).isEqualTo(report("O. Çakır"));
    }

    private static AbsenceReport report(String referee) {
        return AbsenceReport.pending().withReferee(new RefereeInfo(referee, 10, 4.5, null, null, null, null, null, "Eski Var", "Işıl İnce", null, null, null));
    }

    // Kayıt v1 ile ortaktır: v1'in yazdığı alan adları okunur ve aynı biçimde yazılır.
    @Test
    void storesTheSameJsonAsV1() {
        JsonMapper json = JsonMapper.builder().build();
        String stored = "{\"7\":{\"Referee\":\"Oğuzhan Çakır\",\"Var\":\"Sarper Barış Saka\",\"Avar\":\"Işıl İnce\",\"MatchPageId\":null}}";

        assertThat(json.readValue(stored, new TypeReference<Map<Integer, RefereePages.Officials>>() { })).isEqualTo(Map.of(7, CAKIR));
        assertThat(json.writeValueAsString(Map.of(7, CAKIR))).isEqualTo(stored);
    }
}
