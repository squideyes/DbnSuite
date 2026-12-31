namespace DbnSuite.Client.Tape;

/// <summary>
/// The 1-second bars that fall wholly inside a halt. CME printed a few on some dates, seconds from either
/// end of a halt of 5 to 20 seconds. An S1 tape leaves them out: nothing could be traded then.
/// </summary>
internal static class HaltBars
{
    /// <summary>
    /// The most bars a session may lose to its halts. No date has been seen with more than 3; many more would
    /// mean that the market was open and the halt is recorded wrongly, so the tape is refused instead.
    /// </summary>
    public const int Most = 5;

    private const long NanosPerSecond = 1_000_000_000;

    /// <summary>
    /// A bar is cut on receive time, so the second a stop starts in, the one after it, and the
    /// second it ends in can all hold real trades. Only a second wholly past those cannot.
    /// </summary>
    /// <param name="session">The session whose halts to look in.</param>
    /// <param name="second">The bar's second, since the UNIX epoch.</param>
    /// <param name="lead">How far the receive clock runs ahead of the exchange's, in nanoseconds; 0 for none.</param>
    public static bool Holds(SessionDay session, long second, long lead)
    {
        var time = second * NanosPerSecond;

        foreach (var stop in session.Breaks)
        {
            // A receive clock running ahead labels the reopening's first trades before the stop's end.
            if (time - NanosPerSecond > stop.Start && time + NanosPerSecond + lead <= stop.End)
                return true;
        }

        return false;
    }
}
