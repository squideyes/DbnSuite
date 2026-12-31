using DbnSuite.Client.Tape;
using DbnSuite.Client.Time;
using Shouldly;

namespace DbnSuite.Tests.Client.Tapes;

public sealed class OldHoursTests
{
    private const string Es = "ES";
    private const string Ym = "YM";
    private const string Euro = "6E";
    private const string Gold = "GC";
    private const string Crude = "CL";
    private const string TenYear = "ZN";
    private const uint Held = 7;
    private const uint Expiring = 8;
    private const long Second = 1_000_000_000;

    private static readonly DateOnly MemorialDay = new(2011, 5, 30);
    private static readonly DateOnly ExpiryFriday = new(2010, 9, 17);
    private static readonly DateOnly Ordinary = new(2012, 6, 13);

    [Theory]
    [InlineData(Es, "2011-05-30", "10:30")]
    [InlineData(TenYear, "2011-05-30", "12:00")]
    [InlineData(Crude, "2011-05-30", "12:15")]
    [InlineData(Crude, "2014-05-26", "12:00")]
    [InlineData(Es, "2011-11-25", "12:15")]
    [InlineData(Gold, "2011-11-25", "12:45")]
    [InlineData(Es, "2012-04-06", "08:15")]
    [InlineData(Euro, "2012-04-06", "10:15")]
    [InlineData(Es, "2012-10-30", "08:15")]
    [InlineData(Euro, "2010-09-03", "15:15")]
    [InlineData(Es, "2010-12-23", "15:15")]
    [InlineData(Euro, "2013-01-18", "15:15")]
    public void AShortDayClosesWhenItsMarketDid(string root, string date, string close)
    {
        var day = DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture);

        var hours = OldHours.Of(root, day);

        hours.Close.ShouldBe(At(day, TimeOnly.Parse(close, System.Globalization.CultureInfo.InvariantCulture)));
        SessionRules.NotFullEth(day, hours.Open, hours.Close).ShouldNotBeNull();
    }

    [Theory]
    [InlineData(Es, "2011-12-27")]
    [InlineData(Crude, "2014-06-13")]
    [InlineData(Ym, "2014-09-23")]
    [InlineData(Es, "2014-09-26")]
    [InlineData(Gold, "2015-07-01")]
    public void ALateOpenOrABrokenDayIsNotFull(string root, string date) => IsFull(root, date).ShouldBeFalse();

    [Theory]
    [InlineData(Es, "2010-09-03")]
    [InlineData(Es, "2012-11-16")]
    [InlineData(TenYear, "2011-09-30")]
    [InlineData(Crude, "2011-12-27")]
    [InlineData(Ym, "2014-09-26")]
    [InlineData(Es, "2013-01-18")]
    [InlineData(Euro, "2012-10-30")]
    [InlineData(Crude, "2012-07-03")]
    public void AMarketsUsualDayIsFullEvenWhenOthersWereShort(string root, string date) => IsFull(root, date).ShouldBeTrue();

    [Fact]
    public void AHolidayThatStatusSaidNothingOfIsShort()
    {
        var spans = Spans((Held, Usual(MemorialDay)));

        var settled = OldHours.Settle(Es, spans, Bars((Held, MemorialDay)), _ => null)[Held];

        settled.ShouldBe([new TradingSpan(At(MemorialDay.AddDays(-1), new(17, 0)), At(MemorialDay, new(10, 30)))]);
    }

    [Fact]
    public void AnotherContractsExpiryDoesNotShortenTheDay()
    {
        var expiry = At(ExpiryFriday, new(8, 30));
        var spans = Spans((Expiring, Usual(ExpiryFriday) with { End = expiry }));
        var bars = Bars((Held, ExpiryFriday), (Expiring, ExpiryFriday));

        var settled = OldHours.Settle(Es, spans, bars, id => id == Expiring ? expiry : null);

        settled[Held].ShouldBe([Usual(ExpiryFriday)]);
        settled[Expiring].ShouldBe([Usual(ExpiryFriday) with { End = expiry }]);
    }

    [Fact]
    public void ARecordedFullSessionKeepsItsHalts()
    {
        var usual = Usual(Ordinary);
        var halted = usual with { End = usual.Start + 60 * Second };
        var resumed = usual with { Start = halted.End + 60 * Second };

        var settled = OldHours.Settle(Es, Spans((Held, halted), (Held, resumed)), Bars((Held, Ordinary)), _ => null)[Held];

        settled.ShouldBe([halted, resumed]);
    }

    [Fact]
    public void ABarBeforeTheRecordedOpenMovesItToTheUsualOne()
    {
        var late = Usual(Ordinary) with { Start = Usual(Ordinary).Start + 11 * Second };

        var settled = OldHours.Settle(Es, Spans((Held, late)), Bars((Held, Ordinary)), _ => null)[Held];

        settled.ShouldBe([Usual(Ordinary)]);
    }

    [Fact]
    public void ADateWithNoBarsIsLeftAlone()
    {
        var spans = Spans((Held, Usual(MemorialDay)));

        OldHours.Settle(Es, spans, Bars(), _ => null)[Held].ShouldBe(spans[Held]);
    }

    [Fact]
    public void LaterDatesComeFromStatusAlone()
    {
        var date = OldHours.LastDate.AddDays(1);
        var early = Usual(date) with { End = At(date, new(12, 15)) };

        OldHours.Settle(Es, Spans((Held, early)), Bars((Held, date)), _ => null)[Held].ShouldBe([early]);
    }

    private static bool IsFull(string root, string date)
    {
        var day = DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture);
        var (open, close) = OldHours.Of(root, day);

        return SessionRules.NotFullEth(day, open, close) is null;
    }

    private static TradingSpan Usual(DateOnly date) => new(At(date.AddDays(-1), new(17, 0)), At(date, new(16, 0)));

    private static Dictionary<uint, List<TradingSpan>> Spans(params (uint Id, TradingSpan Span)[] spans) =>
        spans.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.Select(s => s.Span).ToList());

    private static Dictionary<uint, Dictionary<DateOnly, long>> Bars(params (uint Id, DateOnly Date)[] bars) =>
        bars.GroupBy(b => b.Id).ToDictionary(g => g.Key, g => g.ToDictionary(b => b.Date, b => Usual(b.Date).Start));

    private static long At(DateOnly date, TimeOnly time)
    {
        var local = date.ToDateTime(time);

        return (new DateTimeOffset(local, Zones.Find(Zones.Default).Value.GetUtcOffset(local)) - DateTimeOffset.UnixEpoch).Ticks * 100;
    }
}
