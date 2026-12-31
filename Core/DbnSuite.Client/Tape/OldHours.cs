using DbnSuite.Client.Time;

namespace DbnSuite.Client.Tape;

/// <summary>
/// Sessions for the years before CME's <c>status</c> records gave each day's open and close, which they first
/// did on 2015-11-19. Until then they held little more than week opens, listings and expiries, so they can't
/// say which days were short. This lists the dates that were, by what the archive's bars show traded.
/// </summary>
/// <remarks>
/// Two markets had shorter usual hours for a while: the equity indexes stopped at 15:15 on Fridays until
/// 2012-11-16, and ZN opened at 17:30 until 2011-09-30. Those are whole sessions of their time, so they aren't
/// listed, and they keep the 17:00 to 16:00 every full day has.
/// </remarks>
internal static class OldHours
{
    /// <summary>The last trade date whose sessions come from here.</summary>
    public static readonly DateOnly LastDate = new(2015, 11, 19);

    private static readonly TimeOnly UsualOpen = new(17, 0);
    private static readonly TimeOnly UsualClose = new(16, 0);

    [Flags]
    private enum Markets
    {
        None = 0,
        CmeIndex = 1,
        CbotIndex = 2,
        Fx = 4,
        Rates = 8,
        Metals = 16,
        Energy = 32,
        Index = CmeIndex | CbotIndex,
        Cbot = CbotIndex | Rates,
        Comex = Metals | Energy,
        All = Index | Fx | Rates | Comex
    }

    // A time from 17:00 on is on the evening before the trade date.
    private static readonly Dictionary<DateOnly, List<(Markets Markets, TimeOnly Time)>> closes = Table(
        // Holidays, until 2013: the indexes stopped before the stock market would have opened for long.
        (Markets.Index, "10:30", "2010-07-05 2010-09-06 2010-11-25 2011-01-17 2011-02-21 2011-05-30 2011-07-04 2011-09-05 2011-11-24 2012-01-16 2012-02-20 2012-05-28 2012-07-04 2012-09-03"),
        (Markets.Fx | Markets.Rates, "12:00", "2010-07-05 2010-09-06 2010-11-25 2011-01-17 2011-02-21 2011-05-30 2011-07-04 2011-09-05 2011-11-24 2012-01-16 2012-02-20 2012-05-28 2012-07-04 2012-09-03"),
        (Markets.Comex, "12:15", "2010-07-05 2010-09-06 2010-11-25 2011-01-17 2011-02-21 2011-05-30 2011-07-04 2011-09-05 2011-11-24 2012-01-16 2012-02-20 2012-05-28 2012-07-04 2012-09-03"),

        // Holidays from 2014: one time for every market.
        (Markets.All, "12:00", "2014-05-26 2014-07-04 2014-09-01 2014-11-27 2015-01-19 2015-02-16 2015-05-25 2015-07-03 2015-09-07"),

        // The day after Thanksgiving, and Christmas Eve.
        (Markets.Index | Markets.Fx | Markets.Rates, "12:15", "2010-11-26 2011-11-25 2012-11-23 2012-12-24 2013-11-29 2013-12-24 2014-11-28 2014-12-24"),
        (Markets.Comex, "12:45", "2010-11-26 2011-11-25 2012-11-23 2012-12-24 2013-11-29 2013-12-24 2014-11-28 2014-12-24"),

        // New Year's Eve 2010, and the days before Independence Day.
        (Markets.Fx | Markets.Rates, "12:15", "2010-12-31"),
        (Markets.Comex, "15:15", "2010-12-31"),
        (Markets.Index, "12:15", "2012-07-03 2013-07-03 2014-07-03"),

        // Good Friday, in the years it traded.
        (Markets.Index, "08:15", "2012-04-06 2015-04-03"),
        (Markets.Fx | Markets.Rates, "10:15", "2012-04-06 2015-04-03"),

        // Hurricane Sandy.
        (Markets.Index, "08:15", "2012-10-29 2012-10-30"),
        (Markets.Rates, "11:00", "2012-10-29"),

        // The day before a holiday.
        (Markets.Fx | Markets.Rates | Markets.Comex, "15:25", "2010-11-24"),
        (Markets.Index, "15:15", "2010-11-24 2010-12-23 2011-04-21"),
        (Markets.Fx | Markets.Rates | Markets.Comex, "15:15", "2010-07-02 2010-09-03 2010-10-08 2011-01-14"),
        (Markets.Fx | Markets.Rates, "15:15", "2011-02-18 2011-05-27 2011-07-01 2011-09-02 2011-10-07 2012-01-13 2012-02-17 2012-05-25 2012-08-31 2012-10-05 2013-01-18 2013-02-15 2013-05-24 2013-08-30 2014-01-17 2014-02-14 2014-05-23 2014-08-29 2015-01-16 2015-02-13 2015-05-22"),

        // Databento's history stops minutes into the session.
        (Markets.Comex, "17:08", "2014-06-13"));

    private static readonly Dictionary<DateOnly, List<(Markets Markets, TimeOnly Time)>> opens = Table(
        // The session after Christmas Day and New Year's Day.
        (Markets.Index | Markets.Fx | Markets.Rates, "05:00", "2011-12-27 2012-01-03 2012-12-26 2013-01-02 2013-12-26 2014-01-02"),

        // Trading, or Databento's history of it, began late.
        (Markets.All, "17:27", "2013-08-21"),
        (Markets.All, "21:00", "2014-08-25"),
        (Markets.Cbot, "06:24", "2014-09-23"),
        (Markets.All & ~Markets.Cbot, "06:22", "2014-09-26"),
        (Markets.Rates, "17:30", "2015-05-13"),
        (Markets.All, "19:45", "2015-07-01"));

    /// <summary>A root's session on a trade date up to <see cref="LastDate"/>, in nanoseconds since the UNIX epoch.</summary>
    public static (long Open, long Close) Of(string root, DateOnly tradeDate)
    {
        var markets = MarketsOf(root);

        return (Nanos(tradeDate, Find(opens, markets, tradeDate) ?? UsualOpen),
            Nanos(tradeDate, Find(closes, markets, tradeDate) ?? UsualClose));
    }

    /// <summary>
    /// Replaces what <c>status</c> made of the old years with the day's real session, for every contract that
    /// traded or has a span on a date with bars. A full session that status recorded stays as it was, halts
    /// included, unless a bar came before it opened. A contract's last session ends with its last trade.
    /// </summary>
    /// <param name="spans">Each instrument's spans, oldest first, after <see cref="SessionRules.Repair"/>.</param>
    /// <param name="firstBars">Each instrument's first bar on each trade date, in nanoseconds.</param>
    /// <param name="lastTrade">The last moment an instrument trades, or null when it isn't known.</param>
    public static Dictionary<uint, List<TradingSpan>> Settle(
        string root,
        IReadOnlyDictionary<uint, List<TradingSpan>> spans,
        IReadOnlyDictionary<uint, Dictionary<DateOnly, long>> firstBars,
        Func<uint, long?> lastTrade)
    {
        var days = firstBars.Values.SelectMany(d => d.Keys).Where(d => d <= LastDate).ToHashSet();
        var settled = new Dictionary<uint, List<TradingSpan>>();

        foreach (var id in spans.Keys.Union(firstBars.Keys))
        {
            var recorded = (spans.GetValueOrDefault(id) ?? []).ToLookup(s => Sessions.TradeDate((ulong)s.Start));
            var firsts = firstBars.GetValueOrDefault(id) ?? [];
            var list = new List<TradingSpan>();

            foreach (var date in recorded.Select(g => g.Key).Union(firsts.Keys).Order())
            {
                var own = recorded[date].OrderBy(s => s.Start).ToList();

                if (!days.Contains(date))
                {
                    list.AddRange(own);
                    continue;
                }

                var (open, close) = Of(root, date);

                if (lastTrade(id) is { } last && last > open && last < close)
                    close = last;

                var isUsual = SessionRules.NotFullEth(date, open, close) is null;
                var opensInTime = own.Count > 0 && (!firsts.TryGetValue(date, out var first) || first >= own[0].Start);

                if (isUsual && opensInTime && SessionRules.NotFullEth(date, own[0].Start, own[^1].End) is null)
                    list.AddRange(own);
                else
                    list.Add(new TradingSpan(open, close));
            }

            settled[id] = list;
        }

        return settled;
    }

    private static Markets MarketsOf(string root) => root.ToUpperInvariant() switch
    {
        "ES" or "MES" or "NQ" or "MNQ" or "RTY" or "M2K" => Markets.CmeIndex,
        "YM" or "MYM" => Markets.CbotIndex,
        "6E" or "M6E" => Markets.Fx,
        "ZN" => Markets.Rates,
        "GC" or "MGC" => Markets.Metals,
        "CL" or "MCL" => Markets.Energy,
        _ => Markets.None
    };

    private static TimeOnly? Find(Dictionary<DateOnly, List<(Markets Markets, TimeOnly Time)>> table, Markets markets, DateOnly date)
    {
        foreach (var (listed, time) in table.GetValueOrDefault(date) ?? [])
        {
            if ((listed & markets) != 0)
                return time;
        }

        return null;
    }

    private static Dictionary<DateOnly, List<(Markets Markets, TimeOnly Time)>> Table(params (Markets Markets, string Time, string Dates)[] rows)
    {
        var table = new Dictionary<DateOnly, List<(Markets Markets, TimeOnly Time)>>();

        foreach (var (markets, time, dates) in rows)
        {
            foreach (var text in dates.Split(' '))
            {
                var date = DateOnly.ParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

                if (!table.TryGetValue(date, out var entries))
                    table[date] = entries = [];

                entries.Add((markets, TimeOnly.ParseExact(time, "HH:mm", System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        return table;
    }

    private static long Nanos(DateOnly tradeDate, TimeOnly time)
    {
        var chicago = Zones.Find(Zones.Default).Value;
        var local = (time >= UsualOpen ? tradeDate.AddDays(-1) : tradeDate).ToDateTime(time);

        return (new DateTimeOffset(local, chicago.GetUtcOffset(local)) - DateTimeOffset.UnixEpoch).Ticks * 100;
    }
}
