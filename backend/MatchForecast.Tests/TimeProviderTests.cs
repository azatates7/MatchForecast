using System.Security.Claims;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Common.Extensions;
using Xunit;

namespace MatchForecast.Tests;

// Saat tek yerden (TimeProvider): "bugün" İstanbul takvimine göre hesaplanır ve sabit bir saatle test edilebilir.
public class TimeProviderTests
{
    private sealed class FixedTime(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    [Fact]
    public void IstanbulToday_FollowsIstanbulCalendar_NotUtc()
    {
        // 9 Aralık 21:30 UTC = 10 Aralık 00:30 İstanbul (UTC+3)
        var clock = new FixedTime(new DateTimeOffset(2026, 12, 9, 21, 30, 0, TimeSpan.Zero));

        Assert.Equal(new DateOnly(2026, 12, 10), clock.GetIstanbulToday());
        Assert.Equal(TimeSpan.FromHours(3), clock.GetIstanbulNow().Offset);
        Assert.Equal(0, clock.GetIstanbulNow().Hour);
    }

    [Fact]
    public void MatchDateAccess_UsesGivenToday()
    {
        var member = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "1")], "test"));
        var today = new DateOnly(2026, 12, 9);

        // Üye: dün, bugün ve yarın (MatchDateAccess.DaysBack / DaysAhead); daha eskisi ve sonrası yok.
        Assert.True(MatchDateAccess.IsAllowed(member, today.AddDays(-1), today));
        Assert.True(MatchDateAccess.IsAllowed(member, today, today));
        Assert.True(MatchDateAccess.IsAllowed(member, today.AddDays(1), today));
        Assert.False(MatchDateAccess.IsAllowed(member, today.AddDays(-2), today));
        Assert.False(MatchDateAccess.IsAllowed(member, today.AddDays(2), today));
    }
}