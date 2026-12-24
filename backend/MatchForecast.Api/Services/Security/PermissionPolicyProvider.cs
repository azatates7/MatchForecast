using System.Security.Claims;
using MatchForecast.Data.Seed;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Security;

/*
 * Yetki (permission) tabanlı yetkilendirme.
 * - Endpoint'e [RequirePermission(PermissionKeys.UsersManage)] yazılır; birden fazla anahtar verilirse BİRİ yeterlidir.
 * - Policy adı "perm:{anahtar}" (veya "perm:a|b"); PermissionPolicyProvider bu adları çalışma anında policy'ye çevirir, yani yeni bir yetki için Program.cs'e kayıt eklemek gerekmez.
 * - Kontrol token'daki "perm" claim'lerine bakar; Admin rolü her yetkiye (sonradan eklenenler dahil) sahiptir.
 * - Admin için 2FA zorunlu: "mfa" claim'i olmayan Admin token'ı (zorunluluk öncesi üretilmiş) hiçbir yetki vermez.
 */
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequirePermissionAttribute : AuthorizeAttribute
{
    public RequirePermissionAttribute(params string[] anyOf) => Policy = PermissionPolicy.Name(anyOf);
}

public static class PermissionPolicy
{
    public const string Prefix = "perm:";
    private const char Separator = '|';

    public static string Name(params string[] anyOf) => Prefix + string.Join(Separator, anyOf);

    // Controller içinde koşullu kontroller için (ör. refresh=true yalnızca forecast.refresh yetkisiyle).
    public static bool HasPermission(ClaimsPrincipal user, string key)
    {
        if (user.IsInRole(RoleNames.Admin))
            return IsAdmin(user);

        return user.HasClaim(JwtTokenService.PermissionClaimType, key);
    }

    /// <summary>
    /// Kullanıcı 2FA'lı Admin mi. Başka role yetki verilerek açılamayacak uçlar için (ör. bet365 oranları).
    /// </summary>
    /// <param name="user">Kullanıcı.</param>
    /// <returns>Admin rolü ve "mfa" claim'i varsa true.</returns>
    public static bool IsAdmin(ClaimsPrincipal user) =>
        user.IsInRole(RoleNames.Admin) && user.HasClaim(c => c.Type == JwtTokenService.TwoFactorClaimType);

    internal static string[]? ParseKeys(string policyName) =>
        policyName.StartsWith(Prefix, StringComparison.Ordinal)
            ? policyName[Prefix.Length..].Split(Separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : null;
}

// "perm:" ile başlamayan adlar (fallback policy, NotGuest...) varsayılan sağlayıcıya bırakılır.
public sealed class PermissionPolicyProvider(IOptions<AuthorizationOptions> options) : DefaultAuthorizationPolicyProvider(options)
{
    public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (PermissionPolicy.ParseKeys(policyName) is not { Length: > 0 } keys)
            return await base.GetPolicyAsync(policyName);

        return new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireAssertion(c => keys.Any(key => PermissionPolicy.HasPermission(c.User, key)))
            .Build();
    }
}