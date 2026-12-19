package com.matchforecast.backendv2.web;

import java.util.Collections;
import java.util.Locale;

import jakarta.servlet.http.HttpServletRequest;
import org.springframework.web.context.request.RequestContextHolder;
import org.springframework.web.context.request.ServletRequestAttributes;

/**
 * İstek diline göre metin seçimi; v1'deki Lang.T ile aynı kural.
 * Accept-Language'daki ilk desteklenen dil (tr, en) kullanılır; başlık yoksa veya desteklenen dil yoksa Türkçe.
 */
public final class Lang {

    private Lang() {
    }

    /**
     * Dile göre metin.
     *
     * @param tr Türkçe metin
     * @param en İngilizce metin
     * @return İstek diline uygun metin
     */
    public static String t(String tr, String en) {
        return isEnglish() ? en : tr;
    }

    /**
     * İsteğin dili İngilizce mi.
     *
     * @return İngilizce ise true
     */
    public static boolean isEnglish() {
        if (!(RequestContextHolder.getRequestAttributes() instanceof ServletRequestAttributes attributes)) {
            return false;
        }

        return isEnglish(attributes.getRequest());
    }

    /**
     * Verilen isteğe göre metin; filtreler gibi istek bağlamının henüz kurulmadığı yerler için.
     *
     * @param request İstek
     * @param tr Türkçe metin
     * @param en İngilizce metin
     * @return İstek diline uygun metin
     */
    public static String t(HttpServletRequest request, String tr, String en) {
        return isEnglish(request) ? en : tr;
    }

    /**
     * Verilen isteğin dili İngilizce mi.
     *
     * @param request İstek
     * @return İngilizce ise true
     */
    public static boolean isEnglish(HttpServletRequest request) {
        if (request.getHeader("Accept-Language") == null) {
            return false;
        }

        for (Locale locale : Collections.list(request.getLocales())) {
            String language = locale.getLanguage();
            if ("en".equals(language)) {
                return true;
            } else if ("tr".equals(language)) {
                return false;
            }
        }

        return false;
    }
}