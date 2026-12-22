package com.matchforecast.backendv2.health;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

/**
 * Bileşen durumlarını izler; v1'deki HealthStateTracker ile aynı kural: değişiklik ancak ardışık kontrollerde aynı kalınca onaylanır.
 * Başlangıçta her bileşen sağlıklı sayılır: açılışta sorunlu olan bileşen de (onaylandıktan sonra) bildirilir.
 */
final class HealthStateTracker {

    /**
     * Adlar e-postada göründüğü için v1'deki HealthStatus değerleriyle aynı.
     */
    enum Status {
        Healthy,
        Degraded,
        Unhealthy
    }

    /**
     * @param status Durum
     * @param description Açıklama
     */
    record Check(Status status, String description) {
    }

    /**
     * @param name Bileşen
     * @param from Önceki durum
     * @param to Yeni durum
     * @param description Açıklama; yoksa null
     */
    record Change(String name, Status from, Status to, String description) {
    }

    private record Candidate(Status status, int count) {
    }

    private final int consecutiveChecks;
    private final Map<String, Status> confirmed = new HashMap<>();
    private final Map<String, Candidate> candidates = new HashMap<>();

    /**
     * @param consecutiveChecks Değişikliğin onaylanması için gereken ardışık kontrol (en az 1)
     */
    HealthStateTracker(int consecutiveChecks) {
        this.consecutiveChecks = Math.max(1, consecutiveChecks);
    }

    /**
     * @param current Bileşenlerin son kontrolü
     * @return Onaylanan değişiklikler
     */
    List<Change> update(Map<String, Check> current) {
        List<Change> changes = new ArrayList<>();
        current.forEach((name, check) -> {
            Status before = confirmed.getOrDefault(name, Status.Healthy);
            if (check.status() == before) {
                candidates.remove(name);

                return;
            }

            Candidate candidate = candidates.get(name);
            int count = candidate != null && candidate.status() == check.status() ? candidate.count() + 1 : 1;
            if (count >= consecutiveChecks) {
                confirmed.put(name, check.status());
                candidates.remove(name);
                changes.add(new Change(name, before, check.status(), check.description()));
            } else {
                candidates.put(name, new Candidate(check.status(), count));
            }
        });

        return changes;
    }
}
