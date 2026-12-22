package com.matchforecast.backendv2.models.common;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;

/**
 * İki dilli metin ({ "tr": "...", "en": "..." }); frontend seçili dile göre alanı seçer.
 *
 * @param tr Türkçe
 * @param en İngilizce
 */
@JsonIgnoreProperties(ignoreUnknown = true)
public record LocalizedText(String tr, String en) {

    public static final LocalizedText EMPTY = new LocalizedText("", "");

    /**
     * Boş olan dil diğeriyle doldurulur (model İngilizce alanı atlarsa ekran boş kalmasın).
     *
     * @param tr Türkçe metin; null olabilir
     * @param en İngilizce metin; null olabilir
     * @return İki dili de dolu metin
     */
    public static LocalizedText of(String tr, String en) {
        String t = tr == null ? "" : tr.strip();
        String e = en == null ? "" : en.strip();

        return new LocalizedText(t.isEmpty() ? e : t, e.isEmpty() ? t : e);
    }
}
