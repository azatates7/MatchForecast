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
}
