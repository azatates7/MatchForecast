package com.matchforecast.backendv2.cache;

/**
 * V1 ile ortak kullanılan Redis anahtarları; v1'deki karşılığı CacheKeys.cs.
 * - Önek (Redis__InstanceName) burada yazılmaz, kullanan sınıf ekler. Sonu ":" olanlara maç numarası gibi bir değer eklenir.
 * - V1'de bir sürüm artırılırsa burada da artırılır; V1KeysTest iki dosyayı karşılaştırır.
 */
public final class V1Keys {

    public static final String FORECAST = "forecast:v6:";
    public static final String FEATURED_OUTCOME = "featured:v1:";
    public static final String ABSENCES_MATCH_DAY = "absences:v1:";
    public static final String ABSENCES_PRELIMINARY = "absences:v1:pre:";
    public static final String MATCH_OVERRIDES = "match-overrides:v1";
    public static final String BROADCAST_PAGES = "broadcast-pages:v1";
    public static final String BROADCAST_PAGES_CHECKED = "broadcast-pages:checked";
    public static final String SCORE_NEWS = "score-news:v1";
    public static final String SCORE_NEWS_CHECKED = "score-news:checked";
    public static final String MATCH_NEWS = "match-news:v1";
    public static final String ABSENCE_NEWS = "absence-news:v1:";
    public static final String COACH_PAGES = "coach-pages:v1";
    public static final String COACH_PAGES_CHECKED = "coach-pages:checked";
    public static final String REFEREE_PAGES = "referee-pages:v1";
    public static final String REFEREE_PAGES_CHECKED = "referee-pages:checked:v2";
    public static final String GOAL_TYPE_MATCHES = "goal-types:matches:v1:";
    public static final String GOAL_TYPES_OF_MATCH = "goal-types:match:v1:";
    public static final String HOME_ACCURACY = "home:accuracy:v5";
    public static final String HOME_ACCURACY_RECENT = "home:accuracy:recent:v2";
    public static final String LOGIN_SHOWCASE = "login:showcase:v1";

    // Durum: kilitler ve kota (sürümlenmez).
    public static final String FORECAST_LOCK = "forecast:lock:";
    public static final String PRE_MATCH_RUNNING = "jobs:pre-match:running";
    public static final String PRE_MATCH_DONE = "jobs:pre-match:done:";
    public static final String HALF_TIME_RUNNING = "jobs:half-time:running";
    public static final String HALF_TIME_DONE = "jobs:half-time:done:";
    public static final String FAVORITE_NOTIFY_RUNNING = "jobs:favorite-notify:running";
    public static final String API_FOOTBALL_QUOTA = "apifootball:quota";
    public static final String API_FOOTBALL_QUOTA_WARNED = "apifootball:quota:warned:";

    private V1Keys() {
    }
}
