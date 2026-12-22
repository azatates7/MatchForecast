package com.matchforecast.backendv2.matches;

import java.util.Locale;
import java.util.Map;

/**
 * API-Football ülke adı (İngilizce, ör. hakem alanındaki "Halil Umut Meler, Turkey") => bayrak kodu; v1'deki CountryCodes listesinin aynısı.
 * Kod API-Football'un bayrak adresiyle aynıdır (media.api-sports.io/flags/{kod}.svg): ISO 3166-1 alfa-2, küçük harf; Birleşik Krallık ülkeleri ayrı (gb-eng, gb-sct, gb-wls, gb-nir).
 * Listede olmayan ülke için null (bayrak gösterilmez). Yeni bir ülke görülürse v1 ile birlikte buraya da eklenir.
 */
public final class CountryCodes {

    // Anahtarlar küçük harf: v1'deki gibi büyük / küçük harf fark etmez.
    private static final Map<String, String> CODES = Map.ofEntries(
        Map.entry("turkey", "tr"), Map.entry("türkiye", "tr"), Map.entry("england", "gb-eng"), Map.entry("scotland", "gb-sct"),
        Map.entry("wales", "gb-wls"), Map.entry("northern ireland", "gb-nir"), Map.entry("spain", "es"), Map.entry("germany", "de"),
        Map.entry("italy", "it"), Map.entry("france", "fr"), Map.entry("netherlands", "nl"), Map.entry("portugal", "pt"),
        Map.entry("belgium", "be"), Map.entry("switzerland", "ch"), Map.entry("austria", "at"), Map.entry("denmark", "dk"),
        Map.entry("norway", "no"), Map.entry("sweden", "se"), Map.entry("finland", "fi"), Map.entry("iceland", "is"),
        Map.entry("ireland", "ie"), Map.entry("poland", "pl"), Map.entry("czech republic", "cz"), Map.entry("czech-republic", "cz"),
        Map.entry("czechia", "cz"), Map.entry("slovakia", "sk"), Map.entry("hungary", "hu"), Map.entry("romania", "ro"),
        Map.entry("bulgaria", "bg"), Map.entry("serbia", "rs"), Map.entry("croatia", "hr"), Map.entry("slovenia", "si"),
        Map.entry("bosnia", "ba"), Map.entry("bosnia and herzegovina", "ba"), Map.entry("montenegro", "me"), Map.entry("north macedonia", "mk"),
        Map.entry("macedonia", "mk"), Map.entry("albania", "al"), Map.entry("kosovo", "xk"), Map.entry("greece", "gr"),
        Map.entry("cyprus", "cy"), Map.entry("malta", "mt"), Map.entry("israel", "il"), Map.entry("russia", "ru"),
        Map.entry("ukraine", "ua"), Map.entry("belarus", "by"), Map.entry("moldova", "md"), Map.entry("georgia", "ge"),
        Map.entry("armenia", "am"), Map.entry("azerbaijan", "az"), Map.entry("kazakhstan", "kz"), Map.entry("lithuania", "lt"),
        Map.entry("latvia", "lv"), Map.entry("estonia", "ee"), Map.entry("luxembourg", "lu"), Map.entry("faroe islands", "fo"),
        Map.entry("san marino", "sm"), Map.entry("andorra", "ad"), Map.entry("brazil", "br"), Map.entry("argentina", "ar"),
        Map.entry("uruguay", "uy"), Map.entry("paraguay", "py"), Map.entry("chile", "cl"), Map.entry("colombia", "co"),
        Map.entry("peru", "pe"), Map.entry("ecuador", "ec"), Map.entry("venezuela", "ve"), Map.entry("bolivia", "bo"),
        Map.entry("usa", "us"), Map.entry("united states", "us"), Map.entry("canada", "ca"), Map.entry("mexico", "mx"),
        Map.entry("costa rica", "cr"), Map.entry("saudi arabia", "sa"), Map.entry("saudi-arabia", "sa"), Map.entry("qatar", "qa"),
        Map.entry("united arab emirates", "ae"), Map.entry("uae", "ae"), Map.entry("iran", "ir"), Map.entry("egypt", "eg"),
        Map.entry("morocco", "ma"), Map.entry("algeria", "dz"), Map.entry("tunisia", "tn"), Map.entry("south africa", "za"),
        Map.entry("japan", "jp"), Map.entry("south korea", "kr"), Map.entry("korea republic", "kr"), Map.entry("china", "cn"),
        Map.entry("australia", "au"), Map.entry("new zealand", "nz"), Map.entry("uzbekistan", "uz"));

    private CountryCodes() {
    }

    /**
     * Ülke adından bayrak kodu.
     *
     * @param country Ülke adı
     * @return Bayrak kodu; bilinmiyorsa null
     */
    public static String fromName(String country) {
        return country == null || country.isBlank() ? null : CODES.get(country.trim().toLowerCase(Locale.ROOT));
    }
}