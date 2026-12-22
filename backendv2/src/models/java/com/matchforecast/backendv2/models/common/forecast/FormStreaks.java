package com.matchforecast.backendv2.models.common.forecast;

/**
 * Bu maçtan önceki seriler (en çok son 10 maç geriye sayılır).
 *
 * @param wins Üst üste galibiyet
 * @param unbeaten Yenilmezlik
 * @param scoring Gol atma
 * @param cleanSheets Gol yememe
 * @param winless Galibiyetsizlik
 * @param conceding Gol yeme
 */
public record FormStreaks(int wins, int unbeaten, int scoring, int cleanSheets, int winless, int conceding) {
}
