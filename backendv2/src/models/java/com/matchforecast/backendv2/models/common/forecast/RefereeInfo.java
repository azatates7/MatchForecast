package com.matchforecast.backendv2.models.common.forecast;

import com.matchforecast.backendv2.models.common.LocalizedText;

/**
 * Maçın hakemi ve kart eğilimi; ad dışındaki alanlar bulunamadıysa null.
 *
 * @param name Ad
 * @param matches Ortalamaların dayandığı maç sayısı
 * @param yellowPerMatch Maç başına sarı kart
 * @param redPerMatch Maç başına kırmızı kart
 * @param penaltiesPerMatch Maç başına penaltı
 * @param foulsPerMatch Maç başına faul
 * @param style Tarzı
 * @param strictness Strict, Balanced, Lenient
 * @param var VAR hakemi
 * @param avar AVAR hakemi
 * @param photo Fotoğraf
 * @param photoSource Fotoğraf atıf sayfası
 * @param country Ülke
 */
public record RefereeInfo(String name, Integer matches, Double yellowPerMatch, Double redPerMatch, Double penaltiesPerMatch, Double foulsPerMatch,
                          LocalizedText style, String strictness, String var, String avar, String photo, String photoSource, String country) {

    /**
     * @param url Fotoğraf
     * @param source Fotoğraf atıf sayfası
     * @return Değiştirilmiş kopya
     */
    public RefereeInfo withPhoto(String url, String source) {
        return new RefereeInfo(name, matches, yellowPerMatch, redPerMatch, penaltiesPerMatch, foulsPerMatch, style, strictness, var, avar, url, source,
            country);
    }

    /**
     * @param newName Hakem
     * @param newVar VAR hakemi
     * @param newAvar AVAR
     * @param newCountry Ülke
     * @return Değiştirilmiş kopya
     */
    public RefereeInfo withOfficials(String newName, String newVar, String newAvar, String newCountry) {
        return new RefereeInfo(newName, matches, yellowPerMatch, redPerMatch, penaltiesPerMatch, foulsPerMatch, style, strictness, newVar, newAvar, photo,
            photoSource, newCountry);
    }
}
