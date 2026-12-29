using DbnSuite.Client;
using DbnSuite.Client.Archive;
using DbnSuite.Client.Tape;
using DbnSuite.Spool;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;

namespace DbnSuite.Tests.Spool;

public sealed class SpoolPassTests : IDisposable
{
    private const string Dataset = "GLBX.MDP3";
    private const string Root = "ES";
    private const string Symbol = "ESZ6";
    private const string Mbo = "mbo";
    private const string TapeKey = "GLBX.MDP3/s1/ES/2026/ES.s1.20261027.tape";
    private const string OldTapeKey = "GLBX.MDP3/s1/ES/2026/ESZ6.s1.20261027.tape";
    private const string CatalogKey = "GLBX.MDP3/catalog/ES.catalog.json";
    private const string LedgerKey = "GLBX.MDP3/spool/ES.json";
    private const string Build = "build-2";
    private const string EarlierBuild = "build-1";
    private const string SetAsideProblem = "ES: 2026-10-27 set aside after stopping DbnSpool 2 times";

    private static readonly DateOnly Monday = new(2026, 10, 26);
    private static readonly DateOnly Tuesday = Monday.AddDays(1);
    private static readonly DateOnly Wednesday = Monday.AddDays(2);

    private const string WentAway = "The archive went away.";
    private static readonly string[] Sources = ["ohlcv-1s", "definition", "statistics", "status"];

    private readonly string home = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly ISpoolEngine engine = Substitute.For<ISpoolEngine>();
    private readonly SpoolOptions options;
    private readonly FolderTapeShelf shelf;
    private HashSet<DateOnly> mboDays = [];

    public SpoolPassTests()
    {
        options = new SpoolOptions { WorkPath = Path.Combine(home, "work") };
        shelf = new FolderTapeShelf(Path.Combine(home, "shelf"));

        engine.Dataset.Returns(Dataset);
        engine.Build.Returns(Build);
        engine.CatalogAsync(Root, Arg.Any<CancellationToken>()).Returns((Result<Catalog>)TestCatalog());
        engine.ProveAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns([new ProofResult(Symbol, "S1 against source", true, null)]);
        engine.BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(c => (Result<BuildReport>)Built(c.ArgAt<DateOnly>(1)));

        Archived(Tuesday);
        Mbos(Monday, Tuesday);
    }

    public void Dispose()
    {
        if (Directory.Exists(home))
            Directory.Delete(home, recursive: true);
    }

    private SpoolPass Pass() => new(engine, shelf, options, NullLogger<SpoolPass>.Instance);

    private static Catalog TestCatalog() => new(Dataset, Root, [],
    [
        TapeFixture.FullDay(Tuesday)
    ]);

    private BuildReport Built(DateOnly date)
    {
        // As the builder does: an L1 tape only when mbo covers the whole date.
        var kinds = mboDays.Contains(date.AddDays(-1)) && mboDays.Contains(date) ? new[] { TapeKind.S1, TapeKind.L1 } : [TapeKind.S1];
        var tapes = new List<TapeOutcome>();

        foreach (var kind in kinds)
        {
            var path = TapePaths.For(options.TapeFolder, Dataset, kind, Root, date);

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [1, 2, 3]);
            tapes.Add(new TapeOutcome(Symbol, kind, path, 1, 3, null));
        }

        return new BuildReport(date, tapes, []);
    }

    private const string FirstTag = "first";
    private const string SecondTag = "second";

    private static Result<IReadOnlyList<StoredDay>> Stored(IEnumerable<DateOnly> days, string tag = "") =>
        days.Select(d => new StoredDay(d, new StoredObject(DbnSyncLayout.Data(Dataset, Mbo, Root, d), 1, tag))).ToList();

    private void Archived(params DateOnly[] days)
    {
        foreach (var schema in Sources)
            engine.DaysAsync(schema, Root, Arg.Any<CancellationToken>()).Returns(Stored(days));
    }

    private void Mbos(params DateOnly[] days)
    {
        mboDays = [.. days];
        engine.DaysAsync(Mbo, Root, Arg.Any<CancellationToken>()).Returns(Stored(days));
    }

    private async Task<SpoolLedger> LedgerAsync() =>
        SpoolLedger.From(await shelf.ReadAsync(LedgerKey, TestContext.Current.CancellationToken));

    [Fact]
    public async Task A_new_date_reaches_the_shelf_with_its_catalog_and_ledger_entry()
    {
        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.ShouldBe(new RootResult(Root, 1, 0, false));
        (await shelf.ReadAsync(TapeKey, TestContext.Current.CancellationToken)).ShouldNotBeNull();
        (await shelf.ReadAsync(CatalogKey, TestContext.Current.CancellationToken)).ShouldNotBeNull();
        (await LedgerAsync()).Spooled(Tuesday).ShouldBe(new SpooledDate(Tuesday, 2, true));
    }

    [Fact]
    public async Task The_work_folder_is_cleared_after_a_date()
    {
        await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        Directory.EnumerateFiles(options.TapeFolder, "*.tape", SearchOption.AllDirectories).ShouldBeEmpty();
        engine.Received(1).Release();
    }

    [Fact]
    public async Task A_second_pass_over_the_same_archive_does_no_work()
    {
        await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Skipped.ShouldBeTrue();
        await engine.Received(1).CatalogAsync(Root, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_date_that_fails_its_proof_stays_off_the_shelf()
    {
        engine.ProveAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns([new ProofResult(Symbol, "S1 against source", false, "a bar differs")]);

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Failed.ShouldBe(1);
        result.FailedDates.ShouldBe("2026-10-27");
        (await shelf.ReadAsync(TapeKey, TestContext.Current.CancellationToken)).ShouldBeNull();
        (await LedgerAsync()).Spooled(Tuesday).ShouldBeNull();
    }

    [Fact]
    public async Task A_failed_date_is_tried_again_when_the_archive_changes()
    {
        engine.BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns((Result<BuildReport>)new Error(TapeErrors.Refused, "A source day is missing."));

        await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        engine.BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(c => (Result<BuildReport>)Built(c.ArgAt<DateOnly>(1)));
        Archived(Tuesday.AddDays(1));
        Mbos(Monday, Tuesday, Tuesday.AddDays(1));

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Spooled.ShouldBe(1);
    }

    [Fact]
    public async Task A_refused_tape_keeps_the_whole_date_off_the_shelf()
    {
        engine.BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(c =>
        {
            var report = Built(c.ArgAt<DateOnly>(1));

            return (Result<BuildReport>)(report with
            {
                Tapes = [.. report.Tapes, new TapeOutcome(Symbol, TapeKind.L1, null, 0, 0, new Error(TapeErrors.Refused, "The book crossed."))]
            });
        });

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Failed.ShouldBe(1);
        (await shelf.ReadAsync(TapeKey, TestContext.Current.CancellationToken)).ShouldBeNull();
    }

    [Fact]
    public async Task A_date_whose_mbo_lacks_its_contract_keeps_its_bar_tapes_and_waits_for_new_mbo()
    {
        NotHeldOnTuesday();

        var first = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        first.Spooled.ShouldBe(1);
        first.Failed.ShouldBe(0);
        (await LedgerAsync()).Spooled(Tuesday).ShouldBe(new SpooledDate(Tuesday, 1, Ticks: false, Mbo: $"{FirstTag}|{FirstTag}"));
        (await shelf.ReadAsync(TapeKey, TestContext.Current.CancellationToken)).ShouldNotBeNull();
    }

    [Fact]
    public async Task A_date_whose_mbo_lacked_its_contract_is_tried_again_only_when_that_mbo_changes()
    {
        NotHeldOnTuesday();
        await Pass().RunAsync(Root, TestContext.Current.CancellationToken);
        Archived(Tuesday, Wednesday);
        mboDays = [Monday, Tuesday, Wednesday];
        engine.DaysAsync(Mbo, Root, Arg.Any<CancellationToken>()).Returns(Stored(mboDays, FirstTag));

        var unchanged = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        unchanged.Spooled.ShouldBe(0);

        engine.DaysAsync(Mbo, Root, Arg.Any<CancellationToken>())
            .Returns(Stored([Monday, Tuesday, Wednesday], SecondTag));

        var refetched = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        refetched.Spooled.ShouldBe(1);
        (await LedgerAsync()).Spooled(Tuesday)!.Ticks.ShouldBeTrue();
    }

    [Fact]
    public async Task A_store_of_old_per_contract_tapes_is_refused_until_it_is_emptied()
    {
        await shelf.PutBytesAsync(OldTapeKey, [1], TestContext.Current.CancellationToken);

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Spooled.ShouldBe(0);
        result.Shelf.ShouldNotBeNull().ShouldContain("old format");
        await engine.DidNotReceive().CatalogAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_ledger_whose_tapes_were_deleted_starts_again()
    {
        await Pass().RunAsync(Root, TestContext.Current.CancellationToken);
        await foreach (var key in shelf.KeysAsync($"{Dataset}/s1/", TestContext.Current.CancellationToken))
            await shelf.DeleteAsync(key, TestContext.Current.CancellationToken);
        await foreach (var key in shelf.KeysAsync($"{Dataset}/l1/", TestContext.Current.CancellationToken))
            await shelf.DeleteAsync(key, TestContext.Current.CancellationToken);
        Archived(Tuesday, Wednesday);
        Mbos(Monday, Tuesday, Wednesday);

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Spooled.ShouldBe(1);
        (await shelf.ReadAsync(TapeKey, TestContext.Current.CancellationToken)).ShouldNotBeNull();
    }

    /// <summary>The build finds Tuesday's contract missing from mbo, once: later builds have it.</summary>
    private void NotHeldOnTuesday()
    {
        var calls = 0;

        engine.DaysAsync(Mbo, Root, Arg.Any<CancellationToken>()).Returns(Stored([Monday, Tuesday], FirstTag));
        engine.BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(c =>
        {
            var report = Built(c.ArgAt<DateOnly>(1));

            if (c.ArgAt<DateOnly>(1) != Tuesday || calls++ > 0)
                return (Result<BuildReport>)report;

            return (Result<BuildReport>)(report with
            {
                Tapes = [.. report.Tapes.Where(t => t.Kind != TapeKind.L1), new TapeOutcome(Symbol, TapeKind.L1, null, 0, 0, new Error(TapeErrors.NotHeld, "Not held."))]
            });
        });
    }

    [Fact]
    public async Task Proving_can_be_turned_off()
    {
        options.Prove = false;

        await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        await engine.DidNotReceive().ProveAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_archive_without_mbo_still_spools_bars()
    {
        Mbos();

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Spooled.ShouldBe(1);
        (await LedgerAsync()).Spooled(Tuesday)!.Ticks.ShouldBeFalse();
    }

    [Fact]
    public async Task A_date_comes_back_when_its_mbo_arrives_later()
    {
        Mbos();

        await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        Mbos(Monday, Tuesday);

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Spooled.ShouldBe(1);
        (await LedgerAsync()).Spooled(Tuesday)!.Ticks.ShouldBeTrue();
    }

    [Fact]
    public async Task Nothing_happens_until_every_schema_has_arrived()
    {
        Archived();

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Skipped.ShouldBeTrue();
        await engine.DidNotReceive().CatalogAsync(Root, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_date_that_stopped_DbnSpool_twice_is_set_aside()
    {
        await StoppedAsync(2, Build);

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.ShouldBe(new RootResult(Root, 0, 1, false, SetAsideProblem, SetAside: 1));
        await engine.DidNotReceive().BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
        (await LedgerAsync()).Attempt(Tuesday)!.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_date_that_stopped_DbnSpool_once_is_tried_again()
    {
        await StoppedAsync(1, Build);

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Spooled.ShouldBe(1);
        (await LedgerAsync()).Attempt(Tuesday).ShouldBeNull();
    }

    [Fact]
    public async Task A_date_set_aside_is_tried_again_once_the_code_changes()
    {
        await StoppedAsync(2, EarlierBuild);

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.ShouldBe(new RootResult(Root, 1, 0, false));
        (await LedgerAsync()).Attempt(Tuesday).ShouldBeNull();
    }

    [Fact]
    public async Task The_attempt_is_on_the_shelf_before_the_work_starts()
    {
        SpoolAttempt? during = null;

        engine.BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(async c =>
        {
            during = (await LedgerAsync()).Attempt(Tuesday);

            return (Result<BuildReport>)Built(c.ArgAt<DateOnly>(1));
        });

        await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        during.ShouldBe(new SpoolAttempt(Tuesday, 1, Build));
    }

    [Fact]
    public async Task A_failed_date_is_not_counted_as_a_stop()
    {
        engine.BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns((Result<BuildReport>)new Error(TapeErrors.Refused, "A source day is missing."));

        await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        (await LedgerAsync()).Attempt(Tuesday).ShouldBeNull();
    }

    [Fact]
    public async Task An_exception_is_not_counted_as_a_stop()
    {
        engine.BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<Result<BuildReport>>(new IOException(WentAway)));

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Failed.ShouldBe(1);
        result.Trouble.ShouldBe($"2026-10-27: {WentAway}");
        (await LedgerAsync()).Attempt(Tuesday).ShouldBeNull();
    }

    [Fact]
    public async Task A_date_that_throws_does_not_hold_up_the_dates_after_it()
    {
        Days(Tuesday, Wednesday);
        Mbos(Monday, Tuesday, Wednesday);
        engine.BuildAsync(Arg.Any<Catalog>(), Tuesday, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<Result<BuildReport>>(new IOException(WentAway)));

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Spooled.ShouldBe(1);
        result.Failed.ShouldBe(1);
        (await LedgerAsync()).Spooled(Wednesday).ShouldNotBeNull();
        (await shelf.ReadAsync(CatalogKey, TestContext.Current.CancellationToken)).ShouldNotBeNull();
    }

    [Fact]
    public async Task A_date_that_threw_is_tried_again_at_the_next_pass_with_the_archive_unchanged()
    {
        engine.BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<Result<BuildReport>>(new IOException(WentAway)));

        await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        engine.BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(c => (Result<BuildReport>)Built(c.ArgAt<DateOnly>(1)));

        var again = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        again.ShouldBe(new RootResult(Root, 1, 0, false));
    }

    [Fact]
    public async Task Dates_that_throw_one_after_another_stop_the_pass()
    {
        Days(Tuesday, Wednesday, Wednesday.AddDays(1), Wednesday.AddDays(2));
        Mbos(Monday, Tuesday, Wednesday, Wednesday.AddDays(1), Wednesday.AddDays(2));
        engine.BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<Result<BuildReport>>(new IOException(WentAway)));

        await Should.ThrowAsync<IOException>(() => Pass().RunAsync(Root, TestContext.Current.CancellationToken));

        await engine.Received(SpoolPass.MostThrowsInARow).BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
        (await LedgerAsync()).Attempts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Running_out_of_memory_is_counted_as_a_stop()
    {
        engine.BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<Result<BuildReport>>(new OutOfMemoryException()));

        await Should.ThrowAsync<OutOfMemoryException>(() => Pass().RunAsync(Root, TestContext.Current.CancellationToken));
        await Should.ThrowAsync<OutOfMemoryException>(() => Pass().RunAsync(Root, TestContext.Current.CancellationToken));

        var third = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        third.ShouldBe(new RootResult(Root, 0, 1, false, SetAsideProblem, SetAside: 1));
        await engine.Received(2).BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_shutdown_is_not_counted_as_a_stop()
    {
        using var stop = new CancellationTokenSource();

        engine.BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns<Result<BuildReport>>(_ =>
        {
            stop.Cancel();

            throw new OperationCanceledException(stop.Token);
        });

        await Should.ThrowAsync<OperationCanceledException>(() => Pass().RunAsync(Root, stop.Token));

        (await LedgerAsync()).Attempt(Tuesday).ShouldBeNull();
    }

    [Fact]
    public async Task Dates_set_aside_are_still_reported_when_the_archive_has_not_changed()
    {
        await StoppedAsync(2, Build);
        await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        var skipped = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        skipped.ShouldBe(new RootResult(Root, 0, 1, true, SetAsideProblem, SetAside: 1));
    }

    [Fact]
    public async Task Mbo_that_stopped_arriving_long_ago_no_longer_holds_bar_tapes_back()
    {
        var later = Tuesday.AddDays(SpoolPlan.MboPatience + 1);

        Days(Tuesday, later);
        Mbos(Monday, Tuesday);

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Spooled.ShouldBe(2);
        (await LedgerAsync()).Spooled(later)!.Ticks.ShouldBeFalse();
    }

    [Fact]
    public async Task Mbo_a_few_days_behind_is_still_waited_for()
    {
        var later = Tuesday.AddDays(SpoolPlan.MboPatience);

        Days(Tuesday, later);
        Mbos(Monday, Tuesday);

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Spooled.ShouldBe(1);
        (await LedgerAsync()).Spooled(later).ShouldBeNull();
    }

    [Fact]
    public async Task The_folder_shelf_leaves_no_temporary_file()
    {
        await shelf.PutBytesAsync(LedgerKey, [1, 2, 3], TestContext.Current.CancellationToken);
        await shelf.PutBytesAsync(LedgerKey, [4, 5], TestContext.Current.CancellationToken);

        (await shelf.ReadAsync(LedgerKey, TestContext.Current.CancellationToken)).ShouldBe([4, 5]);
        Directory.GetFiles(Path.Combine(home, "shelf"), "*.tmp", SearchOption.AllDirectories).ShouldBeEmpty();
    }

    /// <summary>The archive and the catalog both hold these trade dates.</summary>
    private void Days(params DateOnly[] dates)
    {
        Archived(dates);
        engine.CatalogAsync(Root, Arg.Any<CancellationToken>()).Returns((Result<Catalog>)new Catalog(Dataset, Root, [],
            [.. dates.Select(d => TapeFixture.FullDay(d))]));
    }

    [Fact]
    public async Task A_date_that_is_not_a_full_ETH_day_is_never_spooled()
    {
        Archived(Monday, Tuesday);
        Catalogued(TapeFixture.FullDay(Monday), TapeFixture.ShortDay(Tuesday));

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Spooled.ShouldBe(1);
        (await LedgerAsync()).Spooled(Tuesday).ShouldBeNull();
        await engine.DidNotReceive().BuildAsync(Arg.Any<Catalog>(), Tuesday, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Tapes_of_a_date_that_is_not_a_full_ETH_day_leave_the_shelf_and_the_ledger()
    {
        await Pass().RunAsync(Root, TestContext.Current.CancellationToken);
        (await shelf.ReadAsync(TapeKey, TestContext.Current.CancellationToken)).ShouldNotBeNull();

        Archived(Monday, Tuesday, Wednesday);
        Mbos(Monday, Tuesday, Wednesday);
        Catalogued(TapeFixture.FullDay(Monday), TapeFixture.ShortDay(Tuesday), TapeFixture.FullDay(Wednesday));

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Problem.ShouldBeNull();
        (await shelf.ReadAsync(TapeKey, TestContext.Current.CancellationToken)).ShouldBeNull();
        (await LedgerAsync()).Spooled(Tuesday).ShouldBeNull();
        (await LedgerAsync()).Spooled(Wednesday).ShouldNotBeNull();
    }

    [Fact]
    public async Task A_catalog_that_would_empty_the_shelf_takes_nothing_off_it()
    {
        Days(Monday, Tuesday, Wednesday);
        await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        Archived(Monday, Tuesday, Wednesday, Wednesday.AddDays(1));
        Mbos(Monday, Tuesday, Wednesday, Wednesday.AddDays(1));
        Catalogued(TapeFixture.ShortDay(Monday), TapeFixture.ShortDay(Tuesday), TapeFixture.ShortDay(Wednesday));

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Shelf.ShouldNotBeNull().ShouldContain("nothing was removed");
        (await shelf.ReadAsync(TapeKey, TestContext.Current.CancellationToken)).ShouldNotBeNull();
        (await LedgerAsync()).Spooled(Tuesday).ShouldNotBeNull();
    }

    private const string HeldBefore = "ESZ6";
    private const string HeldAfter = "ESH7";

    private const uint HeldBeforeId = 1;
    private const uint HeldAfterId = 2;

    private static CatalogContract Contract(uint id, string symbol) => new()
    {
        InstrumentId = id,
        Symbol = symbol,
        TickRaw = TapeFixture.TickRaw,
        TickValue = 12.5m,
        Year = 2026,
        Month = 12,
        FirstTrade = 0,
        LastTrade = long.MaxValue
    };

    private static CatalogDay Holding(DateOnly date, string held) => TapeFixture.FullDay(date) with { Held = held };

    [Fact]
    public async Task A_date_whose_held_contract_changes_is_made_again_with_the_new_one()
    {
        Catalogued(Holding(Tuesday, HeldBefore));
        await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        Archived(Tuesday, Wednesday);
        Mbos(Monday, Tuesday, Wednesday);
        Catalogued(Holding(Tuesday, HeldAfter), Holding(Wednesday, HeldAfter));

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Shelf.ShouldBeNull();
        result.Spooled.ShouldBe(2);
        await engine.Received(2).BuildAsync(Arg.Any<Catalog>(), Tuesday, Arg.Any<CancellationToken>());
        (await LedgerAsync()).Spooled(Tuesday).ShouldNotBeNull();
    }

    [Theory]
    [InlineData(HeldBeforeId, true)]
    [InlineData(HeldAfterId, false)]
    public async Task A_tape_an_older_version_shelved_is_made_again_only_when_its_own_header_names_another_contract(uint held, bool again)
    {
        var writer = new S1Writer(TapeFixture.Info() with { InstrumentId = held });
        writer.Add(TapeFixture.OpenMicros, TapeFixture.BasePrice, TapeFixture.BasePrice, TapeFixture.BasePrice, TapeFixture.BasePrice, 1);
        var bytes = await TapeFixture.ToBytesAsync(writer);
        await shelf.PutBytesAsync(TapeKey, bytes, TestContext.Current.CancellationToken);
        var ledger = new SpoolLedger();
        ledger.Add(new SpooledDate(Tuesday, 1, Ticks: false));
        await shelf.PutBytesAsync(LedgerKey, ledger.ToBytes(), TestContext.Current.CancellationToken);
        Mbos();
        Catalogued(Holding(Tuesday, HeldAfter));

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Spooled.ShouldBe(again ? 1 : 0);
        (await LedgerAsync()).Spooled(Tuesday)!.Contract.ShouldBe(HeldAfterId);
        (await shelf.ReadAsync(TapeKey, TestContext.Current.CancellationToken))!.SequenceEqual(bytes).ShouldBe(!again);
    }

    [Fact]
    public async Task A_shelved_tape_that_cannot_be_read_is_left_alone()
    {
        await shelf.PutBytesAsync(TapeKey, [1, 2, 3], TestContext.Current.CancellationToken);
        var ledger = new SpoolLedger();
        ledger.Add(new SpooledDate(Tuesday, 1, Ticks: false));
        await shelf.PutBytesAsync(LedgerKey, ledger.ToBytes(), TestContext.Current.CancellationToken);
        Mbos();
        Catalogued(Holding(Tuesday, HeldAfter));

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.ShouldBe(new RootResult(Root, 0, 0, false));
        (await LedgerAsync()).Spooled(Tuesday)!.Contract.ShouldBeNull();
    }

    [Fact]
    public async Task A_date_with_nothing_to_make_is_not_recorded_as_done()
    {
        engine.BuildAsync(Arg.Any<Catalog>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(c => (Result<BuildReport>)new BuildReport(c.ArgAt<DateOnly>(1), [], []));

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.ShouldBe(new RootResult(Root, 0, 0, false));
        (await LedgerAsync()).Spooled(Tuesday).ShouldBeNull();
    }

    [Fact]
    public async Task A_folder_shelf_reads_only_the_start_of_an_object()
    {
        await shelf.PutBytesAsync(TapeKey, [1, 2, 3], TestContext.Current.CancellationToken);

        (await shelf.ReadStartAsync(TapeKey, 2, TestContext.Current.CancellationToken)).ShouldBe([1, 2]);
        (await shelf.ReadStartAsync(TapeKey, 9, TestContext.Current.CancellationToken)).ShouldBe([1, 2, 3]);
        (await shelf.ReadStartAsync(OldTapeKey, 2, TestContext.Current.CancellationToken)).ShouldBeNull();
    }

    [Fact]
    public async Task A_date_whose_held_contract_stays_the_same_is_not_made_again()
    {
        Catalogued(Holding(Tuesday, HeldBefore));
        await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        Archived(Tuesday, Wednesday);
        Mbos(Monday, Tuesday, Wednesday);
        Catalogued(Holding(Tuesday, HeldBefore), Holding(Wednesday, HeldAfter));

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Spooled.ShouldBe(1);
        await engine.Received(1).BuildAsync(Arg.Any<Catalog>(), Tuesday, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_catalog_that_changes_the_contract_of_most_dates_takes_nothing_off_the_shelf()
    {
        Archived(Monday, Tuesday, Wednesday);
        Catalogued(Holding(Monday, HeldBefore), Holding(Tuesday, HeldBefore), Holding(Wednesday, HeldBefore));
        await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        Archived(Monday, Tuesday, Wednesday, Wednesday.AddDays(1));
        Mbos(Monday, Tuesday, Wednesday, Wednesday.AddDays(1));
        Catalogued(Holding(Monday, HeldAfter), Holding(Tuesday, HeldAfter), Holding(Wednesday, HeldAfter));

        var result = await Pass().RunAsync(Root, TestContext.Current.CancellationToken);

        result.Shelf.ShouldNotBeNull().ShouldContain("nothing was removed");
        (await shelf.ReadAsync(TapeKey, TestContext.Current.CancellationToken)).ShouldNotBeNull();
        await engine.Received(1).BuildAsync(Arg.Any<Catalog>(), Tuesday, Arg.Any<CancellationToken>());
    }

    private void Catalogued(params CatalogDay[] days) =>
        engine.CatalogAsync(Root, Arg.Any<CancellationToken>()).Returns((Result<Catalog>)new Catalog(Dataset, Root,
            [Contract(HeldBeforeId, HeldBefore), Contract(HeldAfterId, HeldAfter)], days));

    private async Task StoppedAsync(int count, string build) =>
        await shelf.PutBytesAsync(LedgerKey, new SpoolLedger { Attempts = [new SpoolAttempt(Tuesday, count, build)] }.ToBytes(), TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_folder_shelf_answers_null_for_a_key_it_lacks()
    {
        (await shelf.ReadAsync(TapeKey, TestContext.Current.CancellationToken)).ShouldBeNull();
    }
}
