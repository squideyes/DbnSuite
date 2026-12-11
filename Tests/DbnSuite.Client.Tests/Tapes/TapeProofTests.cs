using DbnSuite.Client.Tape;
using Shouldly;

namespace DbnSuite.Tests.Client.Tapes;

public sealed class TapeProofTests : IDisposable
{
    private const string Ohlcv = "ohlcv-1s";
    private const string BarStreams = "Bar streams S1";
    private const string SourceInsideSession = "Source inside session";
    private const uint ContractId = 11;
    private const long Price = TapeFixture.BasePrice * TapeFixture.TickRaw;
    private const long NanosPerMilli = 1_000_000;

    private static readonly DateOnly TradeDate = TapeFixture.TradeDate;

    private readonly ArchiveFolder archive = new();
    private readonly string tapes = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public TapeProofTests()
    {
        // One bar soon after the open, and one in the last 4-hour bar, which 16:00 cuts short.
        var evening = (ulong)(TapeFixture.OpenSeconds + 60) * TapeFixture.NanosPerSecond;
        var afternoon = (ulong)(TapeFixture.CloseSeconds - 30 * 60) * TapeFixture.NanosPerSecond;

        archive.Add(Ohlcv, TapeFixture.Root, TradeDate.AddDays(-1), Bar(evening));
        archive.Add(Ohlcv, TapeFixture.Root, TradeDate, Bar(afternoon));
    }

    [Fact]
    public async Task BarStreamsPassOnASessionThatClosesAt1600()
    {
        var catalog = CatalogClosingLate(0);

        var results = await ProveAsync(catalog);

        results.Single(r => r.Check == BarStreams).ShouldSatisfyAllConditions(
            r => r.Passed.ShouldBeTrue(),
            r => r.Detail.ShouldBeNull());
    }

    [Fact]
    public async Task BarStreamsPassOnASessionWhoseCloseIsStampedJustAfter1600()
    {
        // CME's status messages from 2015 to 2018 close the session a few milliseconds after 16:00.
        var catalog = CatalogClosingLate(4 * NanosPerMilli);

        var results = await ProveAsync(catalog);

        results.Single(r => r.Check == BarStreams).ShouldSatisfyAllConditions(
            r => r.Passed.ShouldBeTrue(),
            r => r.Detail.ShouldBeNull());
    }

    [Fact]
    public async Task TradingAfterThe1600CloseIsLeftOutOfTheTapeAndReported()
    {
        // Until November 2015, CME kept trading after the 16:00 close, to 16:15 or 16:30.
        var afternoon = (ulong)(TapeFixture.CloseSeconds - 30 * 60) * TapeFixture.NanosPerSecond;
        var afterClose = (ulong)(TapeFixture.CloseSeconds + 10 * 60) * TapeFixture.NanosPerSecond;
        archive.Add(Ohlcv, TapeFixture.Root, TradeDate, Bar(afternoon), Bar(afterClose), Bar(afterClose + TapeFixture.NanosPerSecond));
        var catalog = CatalogClosingLate(0);

        var results = await ProveAsync(catalog);

        results.ShouldAllBe(r => r.Passed);
        results.Single(r => r.Check == SourceInsideSession).Detail.ShouldBe("2 bars traded after the close are left out");
    }

    public void Dispose()
    {
        archive.Dispose();

        if (Directory.Exists(tapes))
            Directory.Delete(tapes, recursive: true);
    }

    private async Task<IReadOnlyList<ProofResult>> ProveAsync(Catalog catalog)
    {
        var cancel = TestContext.Current.CancellationToken;
        var built = await new TapeBuilder(archive.Open(), catalog, tapes).BuildAsync(TradeDate, compress: false, cancel);

        built.Value.Tapes.ShouldHaveSingleItem().Error.ShouldBeNull();

        return await new TapeProof(archive.Open(), catalog, tapes).RunAsync(TradeDate, cancel);
    }

    private static byte[] Bar(ulong time) => DbnBytes.Ohlcv(ContractId, time, Price, Price, Price, Price, 5);

    private static Catalog CatalogClosingLate(long nanos)
    {
        var day = TapeFixture.FullDay(TradeDate, [new CatalogEntry { InstrumentId = ContractId }]);
        var session = day.Sessions[0];

        return new Catalog(TapeFixture.Dataset, TapeFixture.Root, [Contract()],
            [day with { Held = TapeFixture.Symbol, Sessions = [session with { Close = session.Close + nanos }] }]);
    }

    private static CatalogContract Contract() => new()
    {
        InstrumentId = ContractId,
        Symbol = TapeFixture.Symbol,
        TickRaw = TapeFixture.TickRaw,
        TickValue = 12.5m,
        Year = 2026,
        Month = 12,
        FirstTrade = 0,
        LastTrade = long.MaxValue
    };
}
