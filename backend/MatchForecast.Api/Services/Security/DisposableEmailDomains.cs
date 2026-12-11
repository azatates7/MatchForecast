namespace MatchForecast.Api.Services.Security;

/*
 * Geçici (tek kullanımlık) e-posta servisleri; bu adreslerle kayıt olunamaz. Asıl koruma e-posta doğrulama kodudur
 * (kod gelmeyen adresle hesap açılamaz); bu liste kodu alabilen geçici kutuları da keser. Alt alan adları da sayılır
 * (ör. x.mailinator.com). Liste kısa tutulur: en yaygın servisler; yeni bir servis görülürse buraya eklenir.
 */
public static class DisposableEmailDomains
{
    private static readonly HashSet<string> Domains = new(StringComparer.OrdinalIgnoreCase)
    {
        "mailinator.com", "guerrillamail.com", "guerrillamail.net", "guerrillamail.org", "sharklasers.com", "grr.la",
        "10minutemail.com", "10minutemail.net", "temp-mail.org", "temp-mail.io", "tempmail.com", "tempmail.net",
        "tempmailo.com", "tempr.email", "throwawaymail.com", "yopmail.com", "yopmail.net", "yopmail.fr",
        "trashmail.com", "trashmail.de", "getnada.com", "nada.email", "dispostable.com", "maildrop.cc",
        "mailnesia.com", "mintemail.com", "mohmal.com", "emailondeck.com", "fakeinbox.com", "spamgourmet.com",
        "mail.tm", "mail.gw", "dropmail.me", "emailfake.com", "fakemail.net", "burnermail.io", "moakt.com",
        "tmail.ws", "tmpmail.org", "tmpmail.net", "inboxkitten.com", "minuteinbox.com", "mytemp.email"
    };

    public static bool IsDisposable(string email)
    {
        var at = email.LastIndexOf('@');
        if (at < 0)
            return false;

        var domain = email[(at + 1)..].Trim().TrimEnd('.');
        // Alt alan adları: "a.b.mailinator.com" → "b.mailinator.com" → "mailinator.com".
        while (domain.Length > 0)
        {
            if (Domains.Contains(domain))
                return true;

            var dot = domain.IndexOf('.');
            if (dot < 0)
                return false;

            domain = domain[(dot + 1)..];
        }

        return false;
    }
}