package com.matchforecast.backendv2.forecasts.absences;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.ArgumentMatchers.isNull;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.verifyNoInteractions;
import static org.mockito.Mockito.when;

import java.math.BigDecimal;
import java.time.Clock;
import java.time.Instant;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.util.List;

import com.matchforecast.backendv2.ai.AiCompletion;
import com.matchforecast.backendv2.ai.AiException;
import com.matchforecast.backendv2.ai.AiUsageStore;
import com.matchforecast.backendv2.ai.GeminiClient;
import com.matchforecast.backendv2.config.AbsencesProperties;
import com.matchforecast.backendv2.config.AiProperties;
import com.matchforecast.backendv2.config.JobsProperties;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.Squads.FixtureInjury;
import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.AbsenceSource;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.AiScore;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * Google aramalı araştırma: istem, cevap, kaynaklar ve kullanım kaydı (v1'deki GeminiAbsenceResearcherTests örnekleri).
 */
class AbsenceResearcherTest {

    private static final String GROUNDED = """
        { "candidates": [{
            "content": { "parts": [ { "text": "düşünüyorum", "thought": true }, { "text": "```json\\n{\\"players\\":[{\\"team\\":\\"Trabzonspor\\",\\"player\\":\\"Okay Yokuşlu\\",\\"status\\":\\"Injured\\",\\"reason\\":\\"Darbe\\",\\"reasonEn\\":\\"Knock\\"},{\\"team\\":\\"Trabzonspor A.Ş.\\",\\"player\\":\\"Umut Nayir\\",\\"status\\":\\"NotInSquad\\",\\"reason\\":\\"UEFA listesinde yok\\"},{\\"team\\":\\"CSKA Sofia\\",\\"player\\":\\"X. Player\\",\\"status\\":\\"maybe\\"},{\\"team\\":\\"Başka Takım\\",\\"player\\":\\"Y\\",\\"status\\":\\"Injured\\"},{\\"team\\":\\"Trabzonspor\\",\\"player\\":\\"okay yokuşlu\\",\\"status\\":\\"Injured\\"}]}\\n```" } ] },
            "groundingMetadata": { "webSearchQueries": ["Trabzonspor sakat", "CSKA Sofia eksik", "", "trabzonspor sakat"], "groundingChunks": [
              { "web": { "uri": "https://vertexaisearch.example/a", "title": "trabzonspor.org.tr" } },
              { "web": { "uri": "https://vertexaisearch.example/b", "title": "uefa.com" } },
              { "web": { "uri": "https://vertexaisearch.example/c", "title": "trabzonspor.org.tr" } } ] } }],
          "usageMetadata": { "promptTokenCount": 400, "toolUsePromptTokenCount": 600, "candidatesTokenCount": 150, "thoughtsTokenCount": 50 } }
        """;
    private static final String WITH_WRITTEN_SOURCES = """
        { "candidates": [{ "content": { "parts": [ { "text": "{\\"players\\":[],\\"sources\\":[{\\"title\\":\\"Kulüp\\",\\"url\\":\\"https://club.example/news\\"},{\\"title\\":\\"Uydurma\\",\\"url\\":\\"https://club.example/missing\\"},{\\"title\\":\\"Kulüp\\",\\"url\\":\\"https://club.example/news\\"}]}" } ] } }] }
        """;
    private static final MatchSummary MATCH = new MatchSummary(1636402, OffsetDateTime.parse("2026-12-22T20:00:00+03:00"), "UEFA Europa Conference League", "Turkey", "CSKA Sofia", "Trabzonspor", "NS", null, null, null, null, null, 1, 2, null, null, null, null, null, 203, 2026, null);

    private final GeminiClient gemini = mock(GeminiClient.class);
    private final AiUsageStore usage = mock(AiUsageStore.class);
    private final MatchDataProvider data = mock(MatchDataProvider.class);
    private final SourceLinkChecker links = mock(SourceLinkChecker.class);
    private final PublishedScoreChecker publishedScores = mock(PublishedScoreChecker.class);
    private final AbsenceNews news = mock(AbsenceNews.class);

    @BeforeEach
    void noNews() {
        when(news.find(any(), any())).thenReturn(AbsenceNews.Report.EMPTY);
    }

    private AbsenceResearcher researcher(boolean enabled, String apiKey) {
        AiProperties ai = new AiProperties(1000, 0, new AiProperties.Gemini("https://gemini.test/v1beta/", apiKey, "gemini-test", "", null, null));
        AbsencesProperties options = new AbsencesProperties(true, "", "low", 2, 24, 240, BigDecimal.valueOf(14), 5000, 5000, true);

        return new AbsenceResearcher(gemini, usage, data, links, publishedScores, news, ai, options, new JobsProperties(false, false, false, false, false, false, false, enabled, false),
            Clock.fixed(Instant.parse("2026-12-22T09:00:00Z"), ZoneOffset.UTC));
    }

    private void answers(String body) {
        when(gemini.search(anyString(), anyString(), anyString(), anyString())).thenReturn(JsonMapper.builder().build().readTree(body));
    }

    @Test
    void readsPlayersAndSourcesAndRecordsTheBilledUsage() {
        answers(GROUNDED);

        AbsenceReport report = researcher(true, "key").search(MATCH, 0);

        assertThat(report.state()).isEqualTo(AbsenceReport.READY);
        assertThat(report.players()).extracting(p -> p.team() + "|" + p.player() + "|" + p.status()).containsExactly(
            "Trabzonspor|Okay Yokuşlu|Injured", "Trabzonspor|Umut Nayir|NotInSquad", "CSKA Sofia|X. Player|Doubtful");
        assertThat(report.sources()).extracting(AbsenceSource::title).containsExactly("trabzonspor.org.tr", "uefa.com");
        assertThat(report.checkedAt()).isEqualTo(OffsetDateTime.parse("2026-12-22T12:00:00+03:00"));
        verifyNoInteractions(links);
        verify(usage).recordSearch(eq(1636402), eq("gemini-test"), eq(new AiCompletion("", 1000, 200)), eq(2), isNull(), any());
    }

    @Test
    void writtenSourcesAreCheckedAndOneSearchIsAssumed() {
        answers(WITH_WRITTEN_SOURCES);
        AbsenceSource club = new AbsenceSource("Kulüp", "https://club.example/news");
        when(links.reachable(List.of(club, new AbsenceSource("Uydurma", "https://club.example/missing")))).thenReturn(List.of(club));

        AbsenceReport report = researcher(true, "key").search(MATCH, 1);

        assertThat(report.state()).isEqualTo(AbsenceReport.PRELIMINARY);
        assertThat(report.sources()).containsExactly(club);
        verify(usage).recordSearch(eq(1636402), eq("gemini-test"), any(AiCompletion.class), eq(1), isNull(), any());
    }

    @Test
    void failedAndUnreadableSearchesAreRecordedToo() {
        when(gemini.search(anyString(), anyString(), anyString(), anyString())).thenThrow(AiException.upstream("Gemini", 429));
        assertThatThrownBy(() -> researcher(true, "key").search(MATCH, 0)).isInstanceOf(AiException.class);
        verify(usage).recordSearch(eq(1636402), eq("gemini-test"), isNull(), eq(0), eq(429), any());
    }

    @Test
    void unreadableAnswerIsStillBilled() {
        answers("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Bilgi bulamadım.\"}]}}]}");

        assertThatThrownBy(() -> researcher(true, "key").search(MATCH, 0)).isInstanceOf(IllegalArgumentException.class);
        verify(usage).recordSearch(eq(1636402), eq("gemini-test"), any(AiCompletion.class), eq(1), isNull(), any());
    }

    @Test
    void promptCarriesSquadsInjuriesAndDaysLeft() {
        List<LineupPlayer> squad = List.of(new LineupPlayer("O. Yokuşlu", 5, "Midfielder", 501, null));
        when(data.squad(2)).thenReturn(squad);
        when(data.injuries(1636402)).thenReturn(List.of(new FixtureInjury(2, 501, "O. Yokuşlu", FixtureInjury.MISSING, "Red Card")));
        answers(GROUNDED);

        AbsenceReport report = researcher(true, "key").search(MATCH, 0);

        // Gemini'nin bulduğu oyuncu kalır; API'deki ceza kesin olduğu için durumu değişir.
        TeamAbsence okay = report.players().get(0);
        assertThat(okay).isEqualTo(new TeamAbsence("Trabzonspor", "Okay Yokuşlu", TeamAbsence.SUSPENDED, LocalizedText.of("Kırmızı kart cezası", "Red card suspension"),
            501, "Midfielder", 5, null));
        String prompt = AbsenceResearcher.userPrompt(MATCH, 2, java.util.Map.of("Trabzonspor", squad), report.players().subList(0, 1));
        assertThat(prompt).startsWith("Maç: CSKA Sofia (ev) - Trabzonspor (deplasman)\nTurnuva: UEFA Europa Conference League (Turkey)\nTarih: 22 Aralık 2026 20:00\n")
            .contains("maça 2 gün var", "Trabzonspor: 501: O. Yokuşlu", "- Trabzonspor – Okay Yokuşlu: Suspended (Kırmızı kart cezası)", "Hakem: henüz bilinmiyor");
        assertThat(AbsenceResearcher.SYSTEM).startsWith("Sen bir futbol veri asistanısın.").endsWith("Yayıncı bulunamazsa: \"broadcast\": null");
    }

    /**
     * Yapay zeka skorları yalnızca haberi çıkan maçta istenir; doğrulananlar rapora girer ve önbellekten okununca kalır.
     */
    @Test
    void publishedScoresAreSearchedOnlyForBigTurkishMatches() {
        AiScore score = new AiScore("GPT", 2, 1, "Haber", "https://haber.example/derbi");
        when(publishedScores.verify(any(), any(), any())).thenReturn(List.of(score));
        answers(GROUNDED);

        AbsenceReport report = researcher(true, "key").search(MATCH, 0);
        MatchSummary european = new MatchSummary(1636402, MATCH.kickoff(), MATCH.league(), "World", MATCH.homeTeam(), MATCH.awayTeam(), "NS", null, null, null, null, null, 1, 2,
            null, null, null, null, null, 848, 2026, null);
        AbsenceReport foreign = researcher(true, "key").search(european, 0);

        assertThat(report.aiScores()).containsExactly(score);
        assertThat(researcher(true, "key").supplement(MATCH, report).aiScores()).containsExactly(score);
        assertThat(foreign.aiScores()).isNull();
        verify(publishedScores).verify(eq(MATCH), eq(List.of()), eq(List.of("https://vertexaisearch.example/a", "https://vertexaisearch.example/b", "https://vertexaisearch.example/c")));
        verify(gemini).search(anyString(), anyString(), anyString(), org.mockito.ArgumentMatchers.contains("\"aiScores\""));
    }

    @Test
    void cachedReportIsSupplementedWithTheLatestInjuries() {
        when(data.injuries(1636402)).thenReturn(List.of(new FixtureInjury(2, 501, "O. Yokuşlu", FixtureInjury.MISSING, "Yellow Cards")));
        AbsenceReport cached = new AbsenceReport(AbsenceReport.READY, List.of(), List.of(), null, null, null, null, "TRT Spor", 40);

        AbsenceReport report = researcher(false, "key").supplement(MATCH, cached);

        assertThat(report.players()).extracting(TeamAbsence::status).containsExactly(TeamAbsence.SUSPENDED);
        assertThat(report.broadcast()).isEqualTo("TRT Spor");
        assertThat(researcher(false, "key").supplement(MATCH, AbsenceReport.unavailable())).isEqualTo(AbsenceReport.unavailable());
    }

    private static TeamRecentMatch recent(int fixtureId, int daysAgo, boolean league) {
        return new TeamRecentMatch(MATCH.kickoff().minusDays(daysAgo), "X", "W", fixtureId, null, null, null, null, null, null, league, null, null, null);
    }

    /**
     * Bu maçın API listesi yoksa son lig maçının sakatları şüpheli yazılır; cezalılar ve sonradan kadroya girenler alınmaz.
     */
    @Test
    void injuriesOfTheLastLeagueMatchAreDoubtfulWhenTheFixtureHasNoList() {
        when(data.recentMatches(2)).thenReturn(List.of(recent(10, 7, true), recent(11, 3, false), recent(9, 14, true)));
        when(data.injuries(10)).thenReturn(List.of(new FixtureInjury(2, 501, "E. Agbadou", FixtureInjury.MISSING, "Ankle Injury"),
            new FixtureInjury(2, 502, "A. Dönen", FixtureInjury.MISSING, "Knee Injury"), new FixtureInjury(2, 503, "C. Cezalı", FixtureInjury.MISSING, "Yellow Cards"),
            new FixtureInjury(9, 504, "R. Rakip", FixtureInjury.MISSING, "Knee Injury")));
        when(data.finishedLineups(11)).thenReturn(List.of(new TeamLineup("Trabzonspor", null, List.of(), TeamLineup.OFFICIAL, null,
            List.of(new LineupPlayer("A. Dönen", null, null, 502, null)))));
        AbsenceReport cached = new AbsenceReport(AbsenceReport.READY, List.of(), List.of(), null, null, null, null, null, null);

        assertThat(researcher(false, "key").supplement(MATCH, cached).players()).extracting(p -> p.player() + "|" + p.status() + "|" + p.reason().tr())
            .containsExactly("E. Agbadou|Doubtful|Ayak bileği sakatlığı; son lig maçında yoktu");

        // Bu maçın kendi listesi varsa taşınmaz.
        when(data.injuries(1636402)).thenReturn(List.of(new FixtureInjury(2, 505, "B. Yeni", FixtureInjury.MISSING, "Knee Injury")));
        assertThat(researcher(false, "key").supplement(MATCH, cached).players()).extracting(TeamAbsence::player).containsExactly("B. Yeni");
    }

    /**
     * Maç önü haberi, şüpheli bilinen oyuncuyu kesinleştirir ve kaynağı rapora eklenir.
     */
    @Test
    void matchNewsCompletesTheReport() {
        TeamAbsence doubtful = new TeamAbsence("Trabzonspor", "L. Trossard", TeamAbsence.DOUBTFUL, LocalizedText.of("Belirsiz", null), 501, null, null, null);
        TeamAbsence injured = doubtful.with(TeamAbsence.INJURED, LocalizedText.of("Sakatlık", "Injury"));
        AbsenceSource source = new AbsenceSource("Haber", "https://haber.example/1");
        when(news.find(any(), any())).thenReturn(new AbsenceNews.Report(List.of(injured), List.of(source)));

        AbsenceReport report = researcher(false, "key").supplement(MATCH, new AbsenceReport(AbsenceReport.READY, List.of(doubtful), List.of(source), null, null, null, null, null, null));

        assertThat(report.players()).containsExactly(injured);
        assertThat(report.sources()).containsExactly(source);
        assertThat(ApiFootballInjuries.merge(List.of(doubtful), List.of(injured), false)).containsExactly(doubtful);
    }

    @Test
    void searchNeedsTheSettingAKeyAndMonthlyBudget() {
        assertThat(researcher(true, "key").isEnabled()).isTrue();
        assertThat(researcher(false, "key").isEnabled()).isFalse();
        assertThat(researcher(true, " ").isEnabled()).isFalse();

        when(usage.searchQueriesThisMonth()).thenReturn(4999, 5000).thenThrow(new IllegalStateException("db"));
        assertThat(researcher(true, "key").monthlyLimitReached()).isFalse();
        assertThat(researcher(true, "key").monthlyLimitReached()).isTrue();
        assertThat(researcher(true, "key").monthlyLimitReached()).isFalse();
    }
}
