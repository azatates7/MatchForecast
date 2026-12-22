package com.matchforecast.backendv2.models.response.accuracy;

import java.time.LocalDate;

/**
 * @param date Gün
 * @param picks Seçilmiş tahmin
 * @param hits Tutan
 * @param hitRate İsabet; az örnekte null olabilir
 */
public record AccuracyDay(LocalDate date, int picks, int hits, Double hitRate) {
}
