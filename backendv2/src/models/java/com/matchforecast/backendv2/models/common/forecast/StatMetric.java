package com.matchforecast.backendv2.models.common.forecast;

/**
 * Tahmin edilen maç istatistiği; JSON'da ad olarak yazılır ("TotalGoals").
 * SecondHalfGoals modelden istenmez, toplamdan ilk yarı çıkarılarak hesaplanır.
 */
public enum StatMetric {
    HomeGoals,
    AwayGoals,
    TotalGoals,
    FirstHalfGoals,
    Corners,
    YellowCards,
    RedCards,
    SecondHalfGoals,
    Penalties
}
