package com.matchforecast.backendv2.models.response.admin;

import java.time.OffsetDateTime;

/**
 * Maçın bilgisi; v1'deki MatchInfoResponse. Zamanlar İstanbul saatiyle.
 *
 * @param fixtureId Maç numarası
 * @param matchLabel "Ev – Deplasman"
 * @param league Lig
 * @param kickoff Başlama zamanı
 * @param broadcast Elle girilen yayıncı; yoksa null
 * @param detectedBroadcast Araştırmanın bulduğu yayıncı (karşılaştırma için; listede null)
 * @param updatedAt Son değişiklik
 * @param updatedBy Son değiştiren
 */
public record MatchInfoResponse(int fixtureId, String matchLabel, String league, OffsetDateTime kickoff, String broadcast, String detectedBroadcast,
                                OffsetDateTime updatedAt, String updatedBy) {
}
