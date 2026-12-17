namespace MatchForecast.Infrastructure.Sms;

/// <summary>
/// Tek numaraya SMS gönderir.
/// Gönderilemezse exception fırlatır; çağıran kullanıcıya "SMS gönderilemedi" der.
/// </summary>
public interface ISmsSender
{
    /// <summary>
    /// SMS gönderir.
    /// </summary>
    /// <param name="phone">E.164 biçiminde numara (ör. +905321234567)</param>
    /// <param name="message">Mesaj metni</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Gönderim tamamlanınca biten görev</returns>
    Task SendAsync(string phone, string message, CancellationToken cancellationToken);
}