package com.matchforecast.backendv2.web;

import java.util.Collections;
import java.util.Locale;

import jakarta.servlet.http.HttpServletRequest;
import org.springframework.web.context.request.RequestContextHolder;
import org.springframework.web.context.request.ServletRequestAttributes;

/**
 * İstek diline göre metin seçimi; v1'deki Lang ile aynı kural.
 * Accept-Language'daki ilk desteklenen dil (tr, en, de) kullanılır; başlık yoksa veya desteklenen dil yoksa Türkçe.
 * Almancası verilmeyen metin İngilizce döner.
 */
public final class Lang {

    public static final String TURKISH = "tr";
    public static final String ENGLISH = "en";
    public static final String GERMAN = "de";

    private Lang() {
    }

    /**
     * Dile göre metin; Almanca istekte İngilizcesi döner.
     *
     * @param tr Türkçe metin
     * @param en İngilizce metin
     * @return İstek diline uygun metin
     */
    public static String t(String tr, String en) {
        return pick(code(), tr, en, en);
    }

    /**
     * Dile göre metin.
     *
     * @param tr Türkçe metin
     * @param en İngilizce metin
     * @param de Almanca metin
     * @return İstek diline uygun metin
     */
    public static String t(String tr, String en, String de) {
        return pick(code(), tr, en, de);
    }

    /**
     * Verilen isteğe göre metin; filtreler gibi istek bağlamının henüz kurulmadığı yerler için.
     *
     * @param request İstek
     * @param tr Türkçe metin
     * @param en İngilizce metin
     * @param de Almanca metin
     * @return İstek diline uygun metin
     */
    public static String t(HttpServletRequest request, String tr, String en, String de) {
        return pick(code(request), tr, en, de);
    }

    /**
     * İsteğin dili.
     *
     * @return "tr", "en" ya da "de"; istek dışında "tr"
     */
    public static String code() {
        return RequestContextHolder.getRequestAttributes() instanceof ServletRequestAttributes attributes ? code(attributes.getRequest()) : TURKISH;
    }

    /**
     * Verilen isteğin dili.
     *
     * @param request İstek
     * @return "tr", "en" ya da "de"
     */
    public static String code(HttpServletRequest request) {
        if (request.getHeader("Accept-Language") == null) {
            return TURKISH;
        }

        for (Locale locale : Collections.list(request.getLocales())) {
            String language = locale.getLanguage();
            if (TURKISH.equals(language) || ENGLISH.equals(language) || GERMAN.equals(language)) {
                return language;
            }
        }

        return TURKISH;
    }

    private static String pick(String code, String tr, String en, String de) {
        return switch (code) {
            case GERMAN -> de;
            case ENGLISH -> en;
            default -> tr;
        };
    }
}
