package com.matchforecast.backendv2.account;

import java.util.Locale;
import java.util.Set;

/**
 * Geçici (tek kullanımlık) e-posta servisleri; bu adreslerle kayıt olunamaz. V1'deki DisposableEmailDomains ile aynı liste (servis eklenirse iki yerde de güncellenmeli).
 * Asıl koruma e-posta doğrulama kodudur (kod gelmeyen adresle hesap açılamaz); bu liste kodu alabilen geçici kutuları da keser. Alt alan adları da sayılır (ör. x.mailinator.com).
 */
public final class DisposableEmailDomains {

    private static final Set<String> DOMAINS = Set.of(
        "mailinator.com", "guerrillamail.com", "guerrillamail.net", "guerrillamail.org", "sharklasers.com", "grr.la",
        "10minutemail.com", "10minutemail.net", "temp-mail.org", "temp-mail.io", "tempmail.com", "tempmail.net",
        "tempmailo.com", "tempr.email", "throwawaymail.com", "yopmail.com", "yopmail.net", "yopmail.fr",
        "trashmail.com", "trashmail.de", "getnada.com", "nada.email", "dispostable.com", "maildrop.cc",
        "mailnesia.com", "mintemail.com", "mohmal.com", "emailondeck.com", "fakeinbox.com", "spamgourmet.com",
        "mail.tm", "mail.gw", "dropmail.me", "emailfake.com", "fakemail.net", "burnermail.io", "moakt.com",
        "tmail.ws", "tmpmail.org", "tmpmail.net", "inboxkitten.com", "minuteinbox.com", "mytemp.email");

    private DisposableEmailDomains() {
    }

    /**
     * @param email E-posta
     * @return Geçici e-posta servisine aitse true
     */
    public static boolean isDisposable(String email) {
        int at = email.lastIndexOf('@');
        if (at < 0) {
            return false;
        }

        String domain = email.substring(at + 1).strip().toLowerCase(Locale.ROOT);
        while (domain.endsWith(".")) {
            domain = domain.substring(0, domain.length() - 1);
        }

        // Alt alan adları: "a.b.mailinator.com" => "b.mailinator.com" => "mailinator.com".
        while (!domain.isEmpty()) {
            if (DOMAINS.contains(domain)) {
                return true;
            }

            int dot = domain.indexOf('.');
            if (dot < 0) {
                return false;
            }

            domain = domain.substring(dot + 1);
        }

        return false;
    }
}