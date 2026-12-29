using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DbnSuite.Alerts;

/// <summary>A problem that needs a person. Problems with the same key are one problem.</summary>
/// <param name="State">
/// For a problem that lasts until someone fixes its cause: what it covers, such as the dates that failed. It is
/// emailed again only when this changes. Null for a problem emailed again after <see cref="AlertOptions.Every"/>.
/// </param>
public sealed record AlertItem(string Key, string Title, string Detail, string? State = null);

/// <summary>
/// Emails problems that need a person, each one at most once per <see cref="AlertOptions.Every"/>, or, when it has
/// an <see cref="AlertItem.State"/>, once for each state. What was sent is kept in memory, so a restart sends once more.
/// An email that can't be sent is logged and tried again next time; it never stops the caller.
/// </summary>
public sealed class AlertMail(
    IAlertSender sender,
    IOptions<AlertOptions> options,
    TimeProvider clock,
    ILogger<AlertMail> logger)
{
    private readonly Dictionary<string, DateTimeOffset> sentAt = [];
    private readonly Dictionary<string, string> sentState = [];
    private readonly Lock gate = new();

    /// <summary>For the startup log: where alerts go, or that they are off.</summary>
    public string Describe()
    {
        var settings = options.Value;

        if (settings.Enabled)
            return $"emailed to {settings.To} through {settings.Host}";

        // Half a configuration is the likeliest mistake, and "off" alone would hide it.
        if (!string.IsNullOrWhiteSpace(settings.Host))
            return $"off, because a server is set ({settings.Host}) but nobody to send to; set ALERT_TO";

        return string.IsNullOrWhiteSpace(settings.To) ? "off" : $"off, because {settings.To} is set but no server; set SMTP_HOST";
    }

    /// <summary>Forgets a problem that is over, so that it is emailed at once if it comes back.</summary>
    public void Clear(string key)
    {
        lock (gate)
        {
            sentAt.Remove(key);
            sentState.Remove(key);
        }
    }

    /// <summary>Emails the items not already emailed recently, in one message. True when one was sent.</summary>
    public async Task<bool> RaiseAsync(string source, IEnumerable<AlertItem> items, CancellationToken cancel)
    {
        var settings = options.Value;

        if (!settings.Enabled)
            return false;

        var now = clock.GetUtcNow();
        AlertItem[] due;

        lock (gate)
        {
            due = [.. items.DistinctBy(i => i.Key).Where(i => i.State is null
                ? !sentAt.TryGetValue(i.Key, out var at) || now - at >= settings.Every
                : sentState.GetValueOrDefault(i.Key) != i.State)];
        }

        if (due.Length == 0)
            return false;

        var subject = due.Length == 1
            ? $"{source}: {due[0].Title}"
            : $"{source}: {due[0].Title}, and {due.Length - 1} more";

        try
        {
            await sender.SendAsync(subject, Body(source, due, settings.Every), cancel).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            if (!cancel.IsCancellationRequested)
                logger.LogError(e, "Could not email {Count} alerts from {Source}; trying again next time", due.Length, source);

            return false;
        }

        lock (gate)
        {
            foreach (var item in due)
            {
                sentAt[item.Key] = now;

                if (item.State is { } state)
                    sentState[item.Key] = state;
            }
        }

        logger.LogInformation("Emailed {Count} alerts from {Source}: {Subject}", due.Length, source, subject);

        return true;
    }

    internal static string Body(string source, IReadOnlyList<AlertItem> items, TimeSpan every)
    {
        var text = new StringBuilder();

        text.Append(source).AppendLine(items.Count == 1 ? " met a problem that needs a look:" : " met problems that need a look:");
        text.AppendLine();

        foreach (var item in items)
        {
            text.Append("- ").AppendLine(item.Title);
            text.Append("  ").AppendLine(item.Detail);
            text.AppendLine();
        }

        if (items.All(i => i.State is not null))
            text.AppendLine("You are emailed again only when this changes. The logs have the details.");
        else
            text.Append("Each problem is emailed again after ").Append(Describe(every))
                .Append(" if it is still there").Append(items.Any(i => i.State is not null) ? ", except failed dates, only when they change" : "")
                .AppendLine(". The logs have the details.");

        return text.ToString();
    }

    private static string Describe(TimeSpan every) =>
        every.TotalHours >= 1 && every.TotalHours % 1 == 0
            ? every.TotalHours == 1 ? "an hour" : $"{every.TotalHours:0} hours"
            : every.TotalMinutes == 1 ? "a minute" : $"{every.TotalMinutes:0.#} minutes";
}
