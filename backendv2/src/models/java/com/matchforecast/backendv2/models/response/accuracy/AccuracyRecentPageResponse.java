package com.matchforecast.backendv2.models.response.accuracy;

import java.util.List;

/**
 * @param items Sayfadaki maçlar
 * @param nextCursor Sonraki sayfanın imleci; son sayfadaysa null
 */
public record AccuracyRecentPageResponse(List<AccuracyMatch> items, String nextCursor) {
}
