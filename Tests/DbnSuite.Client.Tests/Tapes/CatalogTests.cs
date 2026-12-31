using DbnSuite.Client.Tape;
using Shouldly;

namespace DbnSuite.Tests.Client.Tapes;

public sealed class CatalogTests : IDisposable
{
    private const uint Front = 1;
    private const uint Back = 2;
    private const uint OldNamesake = 3;
    private const uint Odd = 4;
    private const string FrontSymbol = "ESZ6";
    private const string BackSymbol = "ESH7";
    private const string RepeatedSymbol = "ESZ0";
    private const long OneHour = 3_600_000_000_000;
    private const long SettlementRaw = 7_754_250_000_000;
    private const long OpenInterest = 1_936_493;
    private const string StatusSchema = "status";

    private static readonly long Open = TapeFixture.OpenSeconds * TapeFixture.NanosPerSecond;
    private static readonly long Close = TapeFixture.CloseSeconds * TapeFixture.NanosPerSecond;
    private static readonly long Expiry = Close - 7 * OneHour - OneHour / 2;

    private readonly string folder = Path.Combine(Path.GetTempPath(), $"tape-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void ADayKeepsOneSessionForContractsThatShareIt()
    {
        var days = DaysOf(new()
        {
            [Front] = [new TradingSpan(Open, Close)],
            [Back] = [new TradingSpan(Open, Close)]
        });

        days[0].Sessions.Count.ShouldBe(1);
        days[0].Sessions[0].Open.ShouldBe(Open);
    }

    [Fact]
    public void AContractWithItsOwnSessionKeepsIt()
    {
        var days = DaysOf(new()
        {
            [Front] = [new TradingSpan(Open, Close)],
            [Back] = [new TradingSpan(Open, Close)],
            [Odd] = [new TradingSpan(Open, Close - OneHour)]
        });

        var entry = days[0].Contracts.Single(c => c.InstrumentId == Odd);

        days[0].Sessions.Count.ShouldBe(2);
        days[0].Sessions[entry.Session].Close.ShouldBe(Close - OneHour);
    }

    [Fact]
    public void StatisticsLandOnTheirDay()
    {
        var statistics = new Dictionary<(DateOnly, uint), DayStatistics>
        {
            [(TapeFixture.TradeDate, Front)] = new(SettlementRaw, OpenInterest, null)
        };

        var days = Catalog.DaysFrom(TapeFixture.Root, new Dictionary<uint, List<TradingSpan>> { [Front] = [new(Open, Close)] }, statistics, _ => FrontSymbol);

        days[0].Held.ShouldBe(FrontSymbol);
        days[0].Contracts[0].Settlement.ShouldBe(SettlementRaw);
        days[0].Contracts[0].OpenInterest.ShouldBe(OpenInterest);
    }

    [Fact]
    public void ADateChoosesBetweenContractsOfOneName()
    {
        var catalog = Sample();

        var old = catalog.Contract(RepeatedSymbol, new DateOnly(2020, 6, 1));
        var latest = catalog.Contract(RepeatedSymbol);

        old!.InstrumentId.ShouldBe(OldNamesake);
        latest!.InstrumentId.ShouldBe(Odd);
    }

    [Fact]
    public void AnUnusedSecondDefinitionOfANameLosesToTheRealOne()
    {
        var days = Catalog.DaysFrom(TapeFixture.Root,
            new Dictionary<uint, List<TradingSpan>> { [Back] = [new TradingSpan(Open, Close)] },
            new Dictionary<(DateOnly, uint), DayStatistics> { [(TapeFixture.TradeDate, Back)] = new(SettlementRaw, OpenInterest, OpenInterest) },
            _ => FrontSymbol);
        var catalog = new Catalog(TapeFixture.Dataset, TapeFixture.Root,
        [
            Contract(Front, FrontSymbol, Open - 1_000 * OneHour, Close + 1_000 * OneHour),
            Contract(Back, FrontSymbol, Open - 1_000 * OneHour, Close + 1_000 * OneHour)
        ], days);

        var traded = catalog.Contract(FrontSymbol, TapeFixture.TradeDate);
        var holiday = catalog.Contract(FrontSymbol, TapeFixture.TradeDate.AddDays(1));

        traded!.InstrumentId.ShouldBe(Back);
        holiday!.InstrumentId.ShouldBe(Back);
    }

    [Fact]
    public void AnUnknownSymbolIsNull()
    {
        var catalog = Sample();

        var contract = catalog.Contract("NOPE");

        contract.ShouldBeNull();
    }

    [Fact]
    public void TheCalendarGivesAContractItsSession()
    {
        var calendar = new SessionCalendar(Sample());

        var day = calendar.For(FrontSymbol, TapeFixture.TradeDate);

        day!.Open.ShouldBe(Open);
        day.Close.ShouldBe(Close);
        day.RthOpen.ShouldNotBeNull();
    }

    [Fact]
    public void TheCalendarKnowsNothingOfADayWithNoSession()
    {
        var calendar = new SessionCalendar(Sample());

        var day = calendar.For(FrontSymbol, TapeFixture.TradeDate.AddDays(1));

        day.ShouldBeNull();
    }

    [Fact]
    public void TheCalendarKnowsNothingOfAContractNotYetListed()
    {
        var calendar = new SessionCalendar(Sample());

        var day = calendar.For(BackSymbol, TapeFixture.TradeDate);

        day.ShouldBeNull();
    }

    [Fact]
    public void AFullSessionIsAFullDay()
    {
        var catalog = Sample();

        catalog.IsFullDay(TapeFixture.TradeDate).ShouldBeTrue();
        catalog.FullDays.Select(d => d.TradeDate).ShouldBe([TapeFixture.TradeDate]);
    }

    [Fact]
    public void AnEarlyCloseLeavesTheDateOutWhole()
    {
        var catalog = WithSession(new CatalogSession(Open, Close - 4 * OneHour, []));

        catalog.Excluded(TapeFixture.TradeDate).ShouldBe("its session closed Thu 12:00, not 16:00");
        catalog.FullDays.ShouldBeEmpty();
        new SessionCalendar(catalog).For(FrontSymbol, TapeFixture.TradeDate).ShouldBeNull();
    }

    [Fact]
    public void AHaltInsideTheSessionStillLeavesAFullDay()
    {
        var catalog = WithSession(new CatalogSession(Open, Close, [new SessionBreak(Close - OneHour, Close - OneHour / 4)]));

        catalog.IsFullDay(TapeFixture.TradeDate).ShouldBeTrue();
        new SessionCalendar(catalog).For(FrontSymbol, TapeFixture.TradeDate).ShouldNotBeNull();
    }

    [Fact]
    public void ADayIsJudgedByTheSessionItsHeldContractTraded()
    {
        var stray = new CatalogSession(Close - OneHour / 2, Close, []);
        var full = new CatalogSession(Open, Close, []);
        var catalog = Catalogue(new CatalogDay
        {
            TradeDate = TapeFixture.TradeDate,
            Held = FrontSymbol,
            Sessions = [stray, full],
            Contracts = [new CatalogEntry { InstrumentId = Front, Session = 1 }]
        });

        catalog.IsFullDay(TapeFixture.TradeDate).ShouldBeTrue();
    }

    [Fact]
    public void AnotherContractsExpiryLeavesAFullDay()
    {
        var catalog = ExpiryDay(expiring: Back, main: Close, other: Expiry);

        catalog.Day(TapeFixture.TradeDate)!.Contracts.ShouldHaveSingleItem().InstrumentId.ShouldBe(Back);
        catalog.IsFullDay(TapeFixture.TradeDate).ShouldBeTrue();
        new SessionCalendar(catalog).For(FrontSymbol, TapeFixture.TradeDate).ShouldNotBeNull();
    }

    [Fact]
    public void TheHeldContractsOwnExpiryIsNotAFullDay()
    {
        var catalog = ExpiryDay(expiring: Front, main: Expiry, other: Close);

        catalog.Day(TapeFixture.TradeDate)!.Contracts.ShouldHaveSingleItem().InstrumentId.ShouldBe(Back);
        catalog.Excluded(TapeFixture.TradeDate).ShouldBe("its session closed Thu 08:30, not 16:00");
    }

    [Fact]
    public void ADateWithNoSessionIsNotAFullDay()
    {
        Sample().Excluded(TapeFixture.TradeDate.AddDays(1)).ShouldBe("it has no session");
    }

    [Fact]
    public void OnlyTheTapesOfAShortDayInsideTheCatalogAreRemoved()
    {
        var shortDate = TapeFixture.TradeDate.AddDays(1);
        var later = TapeFixture.TradeDate.AddDays(7);
        var shortSession = new CatalogSession(Open + 24 * OneHour, Close + 20 * OneHour, []);
        var catalog = Catalogue(
            new CatalogDay { TradeDate = TapeFixture.TradeDate, Held = FrontSymbol, Sessions = [new CatalogSession(Open, Close, [])], Contracts = [] },
            new CatalogDay { TradeDate = shortDate, Held = FrontSymbol, Sessions = [shortSession], Contracts = [] });

        var kept = Tape(TapeKind.S1, TapeFixture.TradeDate);
        var removed = Tape(TapeKind.L1, shortDate);
        var unjudged = Tape(TapeKind.S1, later);

        TapePaths.RemoveExcluded(folder, catalog).ShouldBe([removed]);
        File.Exists(kept).ShouldBeTrue();
        File.Exists(removed).ShouldBeFalse();
        File.Exists(unjudged).ShouldBeTrue();
    }

    [Theory]
    [InlineData("GLBX.MDP3/s1/ES/2026/ESZ6.s1.20261029.tape", "2026-10-29")]
    [InlineData(@"C:\Tapes\GLBX.MDP3\l1\ES\2026\ESZ6.l1.20261029.tape", "2026-10-29")]
    [InlineData("GLBX.MDP3/catalog/ES.catalog.json", null)]
    public void ATapesNameCarriesItsTradeDate(string key, string? date)
    {
        TapePaths.TradeDateOf(key).ShouldBe(date is null ? null : DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// What one tick is worth, worked out by hand from the exchange's contract specifications: the tick
    /// times what one point of the price is worth. For a price per unit, a point is worth the contract's
    /// size: $0.01 a barrel on 1,000 barrels of CL is $10. A Treasury future is priced in points per 100
    /// of its face, so a point is worth the face over 100: ZN's tick of 1/64 of a point on $100,000 is
    /// 0.015625 × $1,000 = $15.625, and ZT's of 1/256 on $200,000 is 0.00390625 × $2,000 = $7.8125.
    /// </summary>
    [Theory]
    [InlineData("ES", 250_000_000, "IPNT", 50, "USD", "FFIXSX", "12.5")] // 0.25 × $50 an index point
    [InlineData("NQ", 250_000_000, "IPNT", 20, "USD", "FFIXSX", "5")] // 0.25 × $20 an index point
    [InlineData("MNQ", 250_000_000, "IPNT", 2, "USD", "FFIXSX", "0.5")] // 0.25 × $2 an index point
    [InlineData("CL", 10_000_000, "BBL", 1_000, "USD", "FCMXSX", "10")] // $0.01 a barrel × 1,000 barrels
    [InlineData("GC", 100_000_000, "TRYOZ", 100, "USD", "FXXXSX", "10")] // $0.10 an ounce × 100 troy ounces
    [InlineData("MGC", 100_000_000, "TRYOZ", 10, "USD", "FXXXSX", "1")] // $0.10 an ounce × 10 troy ounces
    [InlineData("6E", 50_000, "EUR", 125_000, "USD", "FFCXSX", "6.25")] // $0.00005 a euro × €125,000
    [InlineData("ZT", 3_906_250, "USD", 200_000, "USD", "FFDXSX", "7.8125")] // 1/8 of 1/32 of a point × $200,000 / 100
    [InlineData("Z3N", 3_906_250, "USD", 200_000, "USD", "FFDXSX", "7.8125")] // 1/8 of 1/32 × $200,000 / 100
    [InlineData("ZF", 7_812_500, "USD", 100_000, "USD", "FFDXSX", "7.8125")] // 1/4 of 1/32 × $100,000 / 100
    [InlineData("ZN", 15_625_000, "USD", 100_000, "USD", "FFDXSX", "15.625")] // 1/2 of 1/32 × $100,000 / 100
    [InlineData("TN", 15_625_000, "USD", 100_000, "USD", "FFDXSX", "15.625")] // 1/2 of 1/32 × $100,000 / 100
    [InlineData("TWE", 31_250_000, "USD", 100_000, "USD", "FFDXSX", "31.25")] // 1/32 × $100,000 / 100
    [InlineData("ZB", 31_250_000, "USD", 100_000, "USD", "FFDXSX", "31.25")] // 1/32 × $100,000 / 100
    [InlineData("UB", 31_250_000, "USD", 100_000, "USD", "FFDXSX", "31.25")] // 1/32 × $100,000 / 100
    public async Task ATickIsWorthWhatTheExchangeSays(string root, long tickRaw, string unit, long size, string currency,
        string cfi, string worth)
    {
        var contract = await BuiltContract(root, tickRaw, unit, size, currency, cfi);

        contract.TickValue.ShouldBe(decimal.Parse(worth, System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// A future on a debt instrument that isn't sized in money is not priced per 100 of face. A yield future
    /// is quoted in index points, at $1,000 a point here, so its 0.001 tick is worth $1.
    /// </summary>
    [Fact]
    public async Task ADebtFutureSizedInPointsIsNotPricedPerHundred()
    {
        var contract = await BuiltContract("TEN", 1_000_000, "IPNT", 1_000, "USD", "FFDXSX");

        contract.TickValue.ShouldBe(1m);
    }

    [Fact]
    public async Task ACatalogRoundTrips()
    {
        var catalog = Sample();

        var saved = await catalog.SaveAsync(folder, TestContext.Current.CancellationToken);
        var loaded = await Catalog.LoadAsync(saved.Value, TestContext.Current.CancellationToken);

        loaded.Value.Root.ShouldBe(TapeFixture.Root);
        loaded.Value.Contracts.ShouldBe(catalog.Contracts);
        loaded.Value.Day(TapeFixture.TradeDate)!.Held.ShouldBe(FrontSymbol);
        loaded.Value.Day(TapeFixture.TradeDate)!.Sessions[0].Close.ShouldBe(Close);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    public async Task AContractListedTwiceIsTheOneThatTraded(uint traded)
    {
        var twice = new[] { 1u, 2u }.Select(id => new CatalogContract
        {
            InstrumentId = id,
            Symbol = FrontSymbol,
            TickRaw = TapeFixture.TickRaw,
            TickValue = 12.5m,
            Year = 2026,
            Month = 12,
            FirstTrade = 0,
            LastTrade = long.MaxValue
        }).ToList();
        var catalog = new Catalog(TapeFixture.Dataset, TapeFixture.Root, twice,
            [TapeFixture.FullDay(TapeFixture.TradeDate) with { Held = FrontSymbol, HeldId = traded }]);

        var saved = await catalog.SaveAsync(folder, TestContext.Current.CancellationToken);
        var loaded = await Catalog.LoadAsync(saved.Value, TestContext.Current.CancellationToken);

        loaded.Value.HeldOn(TapeFixture.TradeDate)!.InstrumentId.ShouldBe(traded);
        loaded.Value.Contract(FrontSymbol, TapeFixture.TradeDate)!.InstrumentId.ShouldBe(traded);
    }

    [Fact]
    public async Task AMissingCatalogIsAnIoFailure()
    {
        var loaded = await Catalog.LoadAsync(Path.Combine(folder, "none.json"), TestContext.Current.CancellationToken);

        loaded.Error!.Code.ShouldBe(TapeErrors.Io);
    }

    [Fact]
    public async Task ADamagedCatalogIsCorrupt()
    {
        Directory.CreateDirectory(folder);

        var path = Path.Combine(folder, "bad.json");

        await File.WriteAllTextAsync(path, "{", TestContext.Current.CancellationToken);

        var loaded = await Catalog.LoadAsync(path, TestContext.Current.CancellationToken);

        loaded.Error!.Code.ShouldBe(TapeErrors.Corrupt);
    }

    private string Tape(TapeKind kind, DateOnly date)
    {
        var path = TapePaths.For(folder, TapeFixture.Dataset, kind, TapeFixture.Root, date);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [1, 2, 3]);

        return path;
    }

    /// <summary>
    /// The one contract of a catalog built from an archive holding its definition and one session's status.
    /// </summary>
    /// <param name="size">The contract's size in <paramref name="unit"/>, in whole units.</param>
    private static async Task<CatalogContract> BuiltContract(string root, long tickRaw, string unit, long size, string currency, string cfi)
    {
        using var archive = new ArchiveFolder();

        var date = new DateOnly(2026, 11, 3);

        archive.Add(TestData.Definition, root, date, DbnBytes.Definition(Front, DbnBytes.Start, $"{root}Z6", root,
            DbnSuite.Client.Dbn.DefinitionRecord.Future, tickRaw, DbnBytes.Start, DbnBytes.Utc(2026, 12, 18, 14, 30), 2026, 12,
            unitOfMeasure: unit, unitOfMeasureQuantity: size * 1_000_000_000, currency: currency, cfi: cfi));

        // 17:00 Chicago on 2 November to 16:00 on the 3rd.
        archive.Add(StatusSchema, root, date,
            DbnBytes.Status(Front, DbnBytes.Utc(2026, 11, 2, 23), 7, 0, 0, 'Y'),
            DbnBytes.Status(Front, DbnBytes.Utc(2026, 11, 3, 22), 7, 0, 0, 'N'));

        using var opened = archive.Open();

        var built = await Catalog.BuildAsync(opened, root, null, TestContext.Current.CancellationToken);

        return built.Value.Contracts.ShouldHaveSingleItem();
    }

    private static Catalog WithSession(CatalogSession session) =>
        Catalogue(new CatalogDay { TradeDate = TapeFixture.TradeDate, Held = FrontSymbol, Sessions = [session], Contracts = [] });

    private static Catalog Catalogue(params CatalogDay[] days) => new(TapeFixture.Dataset, TapeFixture.Root,
        [Contract(Front, FrontSymbol, Open - 1_000 * OneHour, Close + 1_000 * OneHour)], days);

    private static IReadOnlyList<CatalogDay> DaysOf(Dictionary<uint, List<TradingSpan>> spans) =>
        Catalog.DaysFrom(TapeFixture.Root, spans, new Dictionary<(DateOnly, uint), DayStatistics>(), _ => null);

    // The front contract is held. The back one closes at another time, and alone has a settlement, as in the years with no volume.
    private static Catalog ExpiryDay(uint expiring, long main, long other)
    {
        var days = Catalog.DaysFrom(TapeFixture.Root,
            new Dictionary<uint, List<TradingSpan>>
            {
                [Front] = [new TradingSpan(Open, main)],
                [Odd] = [new TradingSpan(Open, main)],
                [Back] = [new TradingSpan(Open, other)]
            },
            new Dictionary<(DateOnly, uint), DayStatistics> { [(TapeFixture.TradeDate, Back)] = new DayStatistics(SettlementRaw, null, null) },
            _ => FrontSymbol,
            _ => Front);

        return new Catalog(TapeFixture.Dataset, TapeFixture.Root,
        [
            Contract(Front, FrontSymbol, 0, expiring == Front ? Expiry : long.MaxValue),
            Contract(Back, BackSymbol, 0, expiring == Back ? Expiry : long.MaxValue)
        ], days);
    }

    private static Catalog Sample()
    {
        var days = Catalog.DaysFrom(TapeFixture.Root,
            new Dictionary<uint, List<TradingSpan>> { [Front] = [new TradingSpan(Open, Close)] },
            new Dictionary<(DateOnly, uint), DayStatistics>(),
            _ => FrontSymbol);

        return new Catalog(TapeFixture.Dataset, TapeFixture.Root,
        [
            Contract(Front, FrontSymbol, Open - 1_000 * OneHour, Close + 1_000 * OneHour),
            Contract(Back, BackSymbol, Close + 2_000 * OneHour, Close + 3_000 * OneHour),
            Contract(OldNamesake, RepeatedSymbol, Nanos(2019, 9, 20), Nanos(2020, 12, 18)),
            Contract(Odd, RepeatedSymbol, Nanos(2025, 9, 19), Nanos(2030, 12, 20))
        ], days);
    }

    private static CatalogContract Contract(uint id, string symbol, long first, long last) => new()
    {
        InstrumentId = id,
        Symbol = symbol,
        TickRaw = TapeFixture.TickRaw,
        TickValue = 12.5m,
        Year = 2026,
        Month = 12,
        FirstTrade = first,
        LastTrade = last
    };

    private static long Nanos(int year, int month, int day) =>
        (new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero) - DateTimeOffset.UnixEpoch).Ticks * 100;
}
