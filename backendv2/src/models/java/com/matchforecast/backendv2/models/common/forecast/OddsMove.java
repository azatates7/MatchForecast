package com.matchforecast.backendv2.models.common.forecast;

import java.time.OffsetDateTime;

/**
 * @param key Satırın anahtarı (MarketLine.key)
 * @param from İlk oran
 * @param to Güncel oran
 * @param fromAt İlk oranın alındığı an
 */
public record OddsMove(String key, double from, double to, OffsetDateTime fromAt) {
}
