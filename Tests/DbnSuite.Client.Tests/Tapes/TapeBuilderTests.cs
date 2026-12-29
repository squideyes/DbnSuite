using DbnSuite.Client.Tape;
using Shouldly;

namespace DbnSuite.Tests.Client.Tapes;

public sealed class TapeBuilderTests : IDisposable
{
    private const string Ohlcv = "ohlcv-1s";
    private const string Front = "ESZ6";
    private const string Next = "ESH7";
    private const uint FrontId = 11;
    private const uint NextId = 12;
    private const uint StrangerId = 99;
    private const ulong Evening = (ulong)(TapeFixture.OpenSeconds + 60) * TapeFixture.NanosPerSecond;
    private const ulong Midday = (ulong)(TapeFixture.OpenSeconds + 18 * 3_600) * TapeFixture.NanosPerSecond;
    private const long Price = TapeFixture.BasePrice * TapeFixture.TickRaw;

    private static readonly DateOnly TradeDate = TapeFixture.TradeDate;

    private readonly ArchiveFolder archive = new();
    private readonly string tapes = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public TapeBuilderTests()
    {
        archive.Add(Ohlcv, TapeFixture.Root, TradeDate.AddDays(-1), Bar(FrontId, Evening), Bar(NextId, Evening));
        archive.Add(Ohlcv, TapeFixture.Root, TradeDate, Bar(FrontId, Midday), Bar(NextId, Midday));
    }

    [Fact]
    public async Task ADateHasOneTapeOfTheContractItHolds()
    {
        var builder = new TapeBuilder(archive.Open(), CatalogHolding(Next), tapes);

        var built = await builder.BuildAsync(TradeDate, compress: false, TestContext.Current.CancellationToken);

        var tape = built.Value.Tapes.ShouldHaveSingleItem();
        tape.Error.ShouldBeNull();
        tape.Symbol.ShouldBe(Next);
        tape.Path.ShouldBe(TapePaths.For(tapes, TapeFixture.Dataset, TapeKind.S1, TapeFixture.Root, TradeDate));
        Directory.EnumerateFiles(tapes, "*.tape", SearchOption.AllDirectories).ShouldHaveSingleItem();
        (await Tape.LoadAsync(tape.Path!, TestContext.Current.CancellationToken)).Value.Header.InstrumentId.ShouldBe(NextId);
    }

    [Fact]
    public async Task ARebuildDeletesATapeOfAKindItDidNotMake()
    {
        var stale = TapePaths.For(tapes, TapeFixture.Dataset, TapeKind.L1, TapeFixture.Root, TradeDate);
        Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
        File.WriteAllBytes(stale, [1, 2, 3]);
        var builder = new TapeBuilder(archive.Open(), CatalogHolding(Next), tapes);

        var built = await builder.BuildAsync(TradeDate, compress: false, TestContext.Current.CancellationToken);

        File.Exists(stale).ShouldBeFalse();
        built.Value.Removed.ShouldBe([stale]);
    }

    [Fact]
    public async Task ADateThatHoldsNoContractHasNoTapes()
    {
        var builder = new TapeBuilder(archive.Open(), CatalogHolding(null), tapes);

        var built = await builder.BuildAsync(TradeDate, compress: false, TestContext.Current.CancellationToken);

        built.Value.Tapes.ShouldBeEmpty();
        Directory.Exists(tapes).ShouldBeFalse();
    }

    [Fact]
    public async Task ADateWhoseContractHasNoBarsWhileAnotherTradesIsRefused()
    {
        archive.Add(Ohlcv, TapeFixture.Root, TradeDate.AddDays(-1), Bar(NextId, Evening));
        archive.Add(Ohlcv, TapeFixture.Root, TradeDate, Bar(NextId, Midday));
        var builder = new TapeBuilder(archive.Open(), CatalogHolding(Front), tapes);

        var built = await builder.BuildAsync(TradeDate, compress: false, TestContext.Current.CancellationToken);

        var tape = built.Value.Tapes.ShouldHaveSingleItem();
        tape.Path.ShouldBeNull();
        tape.Error!.Code.ShouldBe(TapeErrors.Refused);
        tape.Error.Message.ShouldBe("ESZ6 has no bars in the session, but ESH7 has 2.");
    }

    [Fact]
    public async Task ADateWhoseContractIsRecordedClosingEarlyOnAFullDayIsRefused()
    {
        var early = TapeFixture.ShortDay(TradeDate).Sessions[0];
        var day = TapeFixture.FullDay(TradeDate, [new CatalogEntry { InstrumentId = NextId, Session = 1 }]) with
        {
            Held = Front,
            Sessions = [early, TapeFixture.FullSession(TradeDate)]
        };
        var catalog = new Catalog(TapeFixture.Dataset, TapeFixture.Root, [Contract(FrontId, Front, 2026), Contract(NextId, Next, 2027)], [day]);
        var builder = new TapeBuilder(archive.Open(), catalog, tapes);

        var built = await builder.BuildAsync(TradeDate, compress: false, TestContext.Current.CancellationToken);

        catalog.IsFullDay(TradeDate).ShouldBeTrue();
        built.Value.Tapes.ShouldHaveSingleItem().Error!.Message
            .ShouldBe("ESZ6 has 2 bars, but its recorded session is not a full one, though the day's is.");
    }

    [Fact]
    public async Task ADateOnWhichNothingTradedHasNoTapesAndNoError()
    {
        archive.Add(Ohlcv, TapeFixture.Root, TradeDate.AddDays(-1), Bar(StrangerId, Evening));
        archive.Add(Ohlcv, TapeFixture.Root, TradeDate, Bar(StrangerId, Midday));
        var builder = new TapeBuilder(archive.Open(), CatalogHolding(Front), tapes);

        var built = await builder.BuildAsync(TradeDate, compress: false, TestContext.Current.CancellationToken);

        built.Value.Tapes.ShouldBeEmpty();
    }

    [Fact]
    public void ATapeIsNamedByRootKindAndDate()
    {
        var path = TapePaths.For(tapes, TapeFixture.Dataset, TapeKind.L1, TapeFixture.Root, TradeDate);

        var date = TapePaths.TradeDateOf(path);

        Path.GetFileName(path).ShouldBe("ES.l1.20261029.tape");
        date.ShouldBe(TradeDate);
    }

    public void Dispose()
    {
        archive.Dispose();

        if (Directory.Exists(tapes))
            Directory.Delete(tapes, recursive: true);
    }

    private static byte[] Bar(uint id, ulong time) => DbnBytes.Ohlcv(id, time, Price, Price, Price, Price, 5);

    private static Catalog CatalogHolding(string? held) => new(TapeFixture.Dataset, TapeFixture.Root,
        [Contract(FrontId, Front, 2026), Contract(NextId, Next, 2027)],
        [TapeFixture.FullDay(TradeDate) with { Held = held }]);

    private static CatalogContract Contract(uint id, string symbol, int year) => new()
    {
        InstrumentId = id,
        Symbol = symbol,
        TickRaw = TapeFixture.TickRaw,
        TickValue = 12.5m,
        Year = year,
        Month = 12,
        FirstTrade = 0,
        LastTrade = long.MaxValue
    };
}
