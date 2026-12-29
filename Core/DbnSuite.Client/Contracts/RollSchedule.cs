using DbnSuite.Client.Archive;
using DbnSuite.Client.Dbn;
using DbnSuite.Client.Time;

namespace DbnSuite.Client.Contracts;

/// <summary>How a continuous series' earlier prices are changed at each roll.</summary>
public enum Adjustment
{
    /// <summary>Prices as traded.</summary>
    None,

    /// <summary>Each roll's gap is added to every earlier price (back-adjustment).</summary>
    Difference,

    /// <summary>Every earlier price is scaled by each roll's ratio, keeping percentage moves.</summary>
    Ratio
}

/// <summary>One change of contract: <see cref="TradeDate"/> is the first trade date <see cref="To"/> is used.</summary>
/// <param name="FromSettle">The old contract's settlement on the session before the roll.</param>
/// <param name="ToSettle">The new contract's settlement on that session.</param>
public sealed record Roll(DateOnly TradeDate, Contract From, Contract To, decimal? FromSettle, decimal? ToSettle)
{
    /// <summary>
    /// The calendar day the schedule changed contract, which decides the prices
    /// a roll adjusts. A weekend puts it before <see cref="TradeDate"/>.
    /// </summary>
    internal DateOnly Changed { get; init; } = TradeDate;

    public decimal? Gap => ToSettle - FromSettle;

    public decimal? Ratio => FromSettle is { } f && f != 0 && ToSettle is { } t ? t / f : null;
}

/// <summary>
/// Which contract a continuous name holds on each trade date. A roll is decided
/// from the last complete session and takes effect at the next session's open,
/// so nothing is decided with hindsight, and a series never rolls back to an
/// earlier contract. Until something has traded, or has open interest, the nearest
/// expiry is held as a guess, and a guess may still give way to an earlier contract.
/// The schedule starts deciding a week before the first date asked for, so a date
/// holds the same contract whatever span it is asked in.
/// </summary>
public sealed class RollSchedule
{
    /// <summary>
    /// Days walked before the first date, so the contract held going into it is
    /// known; data is read a further week back, so that walk has a previous
    /// session to decide from too.
    /// </summary>
    private const int Lookback = 7;

    private const ushort SettlementPrice = 3;
    private const ushort OpenInterest = 9;

    private readonly SortedDictionary<DateOnly, Contract> held;

    private RollSchedule(SymbolSpec series, SortedDictionary<DateOnly, Contract> held, IReadOnlyList<Roll> rolls)
    {
        Series = series;
        this.held = held;
        Rolls = rolls;
    }

    public SymbolSpec Series { get; }

    public IReadOnlyList<Roll> Rolls { get; }

    /// <summary>
    /// Calendar rolls happen this many days before their anchor unless told otherwise:
    /// the equity indexes roll on the Thursday eight days before the third Friday.
    /// Each root's anchor and months are its <see cref="CalendarRule"/>.
    /// </summary>
    public const int DefaultRollDays = 8;

    /// <summary>The contract held on a trade date, or null when none was.</summary>
    public Contract? On(DateOnly tradeDate) => held.GetValueOrDefault(tradeDate);

    /// <summary>
    /// What a price on <paramref name="tradeDate"/> becomes once later rolls are
    /// adjusted for, or <see cref="Errors.NoSettlement"/> when one of those rolls
    /// has no gap or ratio to adjust by.
    /// </summary>
    public Result<Func<decimal?, decimal?>> Adjuster(DateOnly tradeDate, Adjustment adjustment)
    {
        var later = Rolls.Where(r => r.Changed > tradeDate).ToList();

        Func<decimal?, decimal?> adjust = p => p;

        switch (adjustment)
        {
            case Adjustment.Difference:
            {
                if (later.Find(r => r.Gap is null) is { } roll)
                    return Unadjustable(roll, "gap");

                var offset = later.Sum(r => r.Gap!.Value);

                adjust = p => p + offset;
                break;
            }

            case Adjustment.Ratio:
            {
                if (later.Find(r => r.Ratio is null) is { } roll)
                    return Unadjustable(roll, "ratio");

                var factor = later.Aggregate(1m, (f, r) => f * r.Ratio!.Value);

                adjust = p => p * factor;
                break;
            }
        }

        return adjust;
    }

    private static Error Unadjustable(Roll roll, string measure) => new(Errors.NoSettlement,
        $"The roll on {roll.TradeDate:yyyy-MM-dd} from {roll.From.Symbol} to {roll.To.Symbol} has no {measure}: the archive " +
        "has no session before it that both contracts settled, so earlier prices cannot be adjusted. " +
        "Export without adjustment, or add that session's statistics to the archive.");

    /// <summary>Which contract <paramref name="series"/> holds on each of <paramref name="tradeDates"/>.</summary>
    /// <param name="rollDays">For a <c>.c.</c> name: days before the root's anchor, or null for its <see cref="CalendarRule"/>.</param>
    public static async Task<Result<RollSchedule>> BuildAsync(DbnArchive archive, SymbolSpec series, DateSpan tradeDates,
        int? rollDays, IProgress<long>? progress, CancellationToken cancel)
    {
        if (series.Kind != SymbolKind.Continuous)
            throw new ArgumentException("Only a continuous name has a roll schedule.", nameof(series));

        if (Sessions.Unsupported(archive.Dataset) is { } unsupported)
            return unsupported;

        var listed = await archive.ContractsAsync(series.Root, progress, cancel).ConfigureAwait(false);

        if (!listed.IsSuccess)
            return listed.Error!;

        var outrights = listed.Value.Where(c => !c.IsSpread && c.Expiration is not null).ToList();
        // CME reuses an expired contract's id, so an id can name two contracts; on any date only one of them is live.
        var ids = outrights.Select(c => c.InstrumentId).ToHashSet();
        var calendar = CalendarRule.For(series.Root).WithDays(rollDays);
        var walkFrom = tradeDates.From.AddDays(-Lookback);
        var days = new DateSpan(walkFrom.AddDays(-Lookback), tradeDates.To);

        StatisticSeries statistics;
        Dictionary<DateOnly, Dictionary<uint, decimal>> volumes;

        try
        {
            statistics = await StatisticsAsync(archive, series.Root, days, ids, progress, cancel).ConfigureAwait(false);
            volumes = series.Rule == 'v'
                ? await VolumesAsync(archive, series.Root, days, ids, progress, cancel).ConfigureAwait(false)
                : [];
        }
        catch (ArchiveException e)
        {
            return e.Error;
        }

        var held = new SortedDictionary<DateOnly, Contract>();
        var rolls = new List<Roll>();

        // What each rank up to the one asked for holds: a rank above 0 follows from the ranks below it.
        var currents = new Contract?[series.Rank + 1];

        // False until there is something to rank by: before that, what is held is only the nearest expiry listed.
        var decided = series.Rule == 'c';

        for (var date = walkFrom; date <= tradeDates.To; date = date.AddDays(1))
        {
            // The week before the span only learns what is held going into it.
            var asked = date >= tradeDates.From;

            var opens = Sessions.SessionStart(date);
            var live = outrights
                .Where(c => c.Expiration > opens && (c.FirstTrade is null || c.FirstTrade <= opens))
                .ToList();

            var measure = series.Rule switch
            {
                'c' => null,
                'v' => VolumeBefore(volumes, date),
                _ => statistics.Latest(OpenInterest, opens, quantity: true)
            };

            var ranked = measure is null
                ? live.Where(c => calendar.Holds(c) && calendar.LeavesOn(c) > date).OrderBy(c => c.Expiration).ToList()
                : Rank(live, measure);

            // A guess binds nothing: a root's first contracts can be listed after its later ones, as RTY's were in 2017.
            if (Picks(ranked, currents, opens, mayGoBack: !decided) is not { } picks)
                continue;

            decided |= measure is { Count: > 0 };

            var current = currents[series.Rank];
            var pick = picks[series.Rank];

            picks.CopyTo(currents, 0);

            // A change on the first date adjusts nothing asked for, so it is no roll of this span.
            // Nor is one guess giving way to an earlier contract, before anything has traded.
            if (date > tradeDates.From && current is not null && pick != current && (decided || pick.Expiration > current.Expiration))
            {
                var (f, t) = statistics.Settlements(current.InstrumentId, pick.InstrumentId, opens);

                // Decided over a weekend, it is first used on the Monday.
                rolls.Add(new Roll(Sessions.FirstTradeDate(date), current, pick, f, t) { Changed = date });
            }

            if (asked)
                held[date] = pick;
        }

        return new RollSchedule(series, held, rolls);
    }

    /// <summary>
    /// What each rank holds on a date, or null when there aren't enough contracts. Rank 0 takes the
    /// best by the rule; each rank after takes the best of those expiring after the rank below's.
    /// None goes back to an earlier contract while the one it holds still trades and still comes
    /// after the rank below, so a rank above 0 never copies a lower one after a roll.
    /// </summary>
    /// <param name="mayGoBack">What is held was only a guess, so an earlier contract may replace it.</param>
    private static Contract[]? Picks(List<Contract> ranked, Contract?[] currents, DateTimeOffset opens, bool mayGoBack)
    {
        var picks = new Contract[currents.Length];

        for (var r = 0; r < picks.Length; r++)
        {
            var after = r == 0 ? null : picks[r - 1].Expiration;
            var candidates = ranked.Where(c => after is null || c.Expiration > after).ToList();

            if (candidates.Count == 0)
                return null;

            var pick = candidates[0];

            if (!mayGoBack && currents[r] is { } current && pick.Expiration < current.Expiration && current.Expiration > opens
                && (after is null || current.Expiration > after))
            {
                pick = current;
            }

            picks[r] = pick;
        }

        return picks;
    }

    /// <summary>Contracts by a measure, largest first; a contract with none comes last, by expiry.</summary>
    private static List<Contract> Rank(List<Contract> live, IReadOnlyDictionary<uint, decimal> measure) =>
        [.. live.OrderByDescending(c => measure.GetValueOrDefault(c.InstrumentId)).ThenBy(c => c.Expiration)];

    /// <summary>Each contract's volume in the latest session before <paramref name="date"/> that had any.</summary>
    private static IReadOnlyDictionary<uint, decimal> VolumeBefore(Dictionary<DateOnly, Dictionary<uint, decimal>> volumes,
        DateOnly date) =>
        volumes.Where(v => v.Key < date && v.Value.Values.Sum() > 0).OrderByDescending(v => v.Key)
            .Select(v => v.Value).FirstOrDefault() ?? [];

    private static async Task<Dictionary<DateOnly, Dictionary<uint, decimal>>> VolumesAsync(DbnArchive archive, string root,
        DateSpan days, HashSet<uint> outrights, IProgress<long>? progress, CancellationToken cancel)
    {
        var volumes = new Dictionary<DateOnly, Dictionary<uint, decimal>>();

        await foreach (var record in RecordsAsync(archive, "ohlcv-1s", root, days, progress, cancel).ConfigureAwait(false))
        {
            if (record is not OhlcvRecord bar || !outrights.Contains(bar.InstrumentId))
                continue;

            var date = Sessions.TradeDate(bar.TsEvent);

            if (!volumes.TryGetValue(date, out var day))
                volumes[date] = day = [];

            day[bar.InstrumentId] = day.GetValueOrDefault(bar.InstrumentId) + bar.Volume;
        }

        return volumes;
    }

    private static async Task<StatisticSeries> StatisticsAsync(DbnArchive archive, string root, DateSpan days,
        HashSet<uint> outrights, IProgress<long>? progress, CancellationToken cancel)
    {
        var series = new StatisticSeries();

        await foreach (var record in RecordsAsync(archive, "statistics", root, days, progress, cancel).ConfigureAwait(false))
        {
            if (record is StatRecord s && outrights.Contains(s.InstrumentId) && s.StatType is SettlementPrice or OpenInterest)
                series.Add(s);
        }

        return series;
    }

    /// <summary>
    /// Every record of a schema over a span of UTC days; days the archive lacks are
    /// skipped, but a day it could not give is an <see cref="ArchiveException"/>.
    /// </summary>
    private static async IAsyncEnumerable<DbnRecord> RecordsAsync(DbnArchive archive, string schema, string root, DateSpan days,
        IProgress<long>? progress, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancel)
    {
        for (var day = days.From; day <= days.To; day = day.AddDays(1))
        {
            var opened = await archive.OpenAsync(schema, root, day, cancel).ConfigureAwait(false);

            if (!opened.IsSuccess)
            {
                if (opened.Error!.Code is Errors.NotStored or Errors.NoData)
                    continue;

                throw new ArchiveException(opened.Error);
            }

            await using var reader = opened.Value;

            await foreach (var record in reader.ReadAsync(cancel).ConfigureAwait(false))
                yield return record;

            progress?.Report(1);
        }
    }

    /// <summary>Settlements and open interest, each instrument's values in time order.</summary>
    private sealed class StatisticSeries
    {
        private readonly List<StatRecord> records = [];

        public void Add(StatRecord record) => records.Add(record);

        /// <summary>
        /// Two instruments' settlements from one session: the latest, published
        /// before <paramref name="before"/>, that both settled. Prices from two
        /// different sessions would make a gap that is no spread at all, so with
        /// no session in common there are none.
        /// </summary>
        public (decimal? From, decimal? To) Settlements(uint from, uint to, DateTimeOffset before)
        {
            var cutoff = (ulong)((before - DateTimeOffset.UnixEpoch).Ticks * 100);
            var sessions = new Dictionary<DateOnly, (Published? From, Published? To)>();

            foreach (var r in records)
            {
                if (r.StatType != SettlementPrice || r.TsEvent >= cutoff || r.Price is not { } price
                    || (r.InstrumentId != from && r.InstrumentId != to))
                    continue;

                var session = SessionOf(r);
                var (f, t) = sessions.GetValueOrDefault(session);
                var value = new Published(r.TsEvent, price);

                // The later of two publications for one session is the one that counts.
                if (r.InstrumentId == from && (f is null || r.TsEvent >= f.Value.At))
                    f = value;

                if (r.InstrumentId == to && (t is null || r.TsEvent >= t.Value.At))
                    t = value;

                sessions[session] = (f, t);
            }

            foreach (var (_, (f, t)) in sessions.OrderByDescending(s => s.Key))
            {
                if (f is { } a && t is { } b)
                    return (a.Value, b.Value);
            }

            return (null, null);
        }

        /// <summary>The session a settlement is for: its reference date, or else the trade date it was published in.</summary>
        private static DateOnly SessionOf(StatRecord r) => r.TsRef == DbnTime.Undefined
            ? Sessions.TradeDate(r.TsEvent)
            : DateOnly.FromDateTime(DbnTime.ToTime(r.TsRef).UtcDateTime);

        private readonly record struct Published(ulong At, decimal Value);

        /// <summary>Each instrument's latest value of a statistic published before <paramref name="before"/>.</summary>
        public IReadOnlyDictionary<uint, decimal> Latest(ushort statType, DateTimeOffset before, bool quantity)
        {
            var cutoff = (ulong)((before - DateTimeOffset.UnixEpoch).Ticks * 100);
            var latest = new Dictionary<uint, (ulong At, decimal Value)>();

            foreach (var r in records)
            {
                if (r.StatType != statType || r.TsEvent >= cutoff)
                    continue;

                decimal? value = quantity
                    ? r.Quantity == StatRecord.UndefinedQuantity ? null : r.Quantity
                    : r.Price;

                if (value is { } v && (!latest.TryGetValue(r.InstrumentId, out var seen) || r.TsEvent >= seen.At))
                    latest[r.InstrumentId] = (r.TsEvent, v);
            }

            return latest.ToDictionary(l => l.Key, l => l.Value.Value);
        }
    }
}
