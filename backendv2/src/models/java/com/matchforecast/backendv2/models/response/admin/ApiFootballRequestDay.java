package com.matchforecast.backendv2.models.response.admin;

import java.time.LocalDate;

/**
 * @param date Gün
 * @param requests İstek
 * @param failures Başarısız
 */
public record ApiFootballRequestDay(LocalDate date, int requests, int failures) {
}
