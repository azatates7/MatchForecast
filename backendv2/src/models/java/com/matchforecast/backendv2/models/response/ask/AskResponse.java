package com.matchforecast.backendv2.models.response.ask;

import java.util.List;

/**
 * Sorunun cevabı ve dayandığı kayıtlar; v1'deki AskResponse ile aynı gövde.
 *
 * @param answer Cevap, istek dilinde düz metin
 * @param sources Cevabın dayandığı maçlar; kayıt bulunamadıysa boş
 */
public record AskResponse(String answer, List<AskSource> sources) {
}
