package com.matchforecast.backendv2.fixtures;

import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.matches.MatchSummary;

/**
 * Önümüzdeki haftaların maçları; v1'deki FixtureCalendar ile aynı alanlar ve aynı dosya biçimi (camelCase).
 *
 * @param updatedAt Son yenileme anı
 * @param from İlk gün
 * @param to Son gün
 * @param missingDays Alınamayan günler (maçları önceki dosyadan kalır)
 * @param matches Maçlar, başlama saatine göre
 */
public record FixtureCalendar(OffsetDateTime updatedAt, LocalDate from, LocalDate to, List<LocalDate> missingDays, List<MatchSummary> matches) {

    /**
     * Dosyada olmayan liste boş sayılır.
     */
    public FixtureCalendar {
        missingDays = missingDays == null ? List.of() : List.copyOf(missingDays);
        matches = matches == null ? List.of() : List.copyOf(matches);
    }
}
