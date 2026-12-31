# Changelog

What changed in each release of the **DbnSuite.Client** library and the
**DbnSuite.Fetch** (`dbnf`) tool on NuGet, newest first. Before 0.3.0 they were
DbnClient and DbnFetch. Breaking changes come first in each
release. The format follows [Keep a Changelog](https://keepachangelog.com), and
versions follow [Semantic Versioning](https://semver.org).

## 0.7.7 (2026-12-31)

### Fixed

- **A date with a few bars inside a trading halt gets its S1 tape.** `tape build` made one that
  `tape verify` and DbnSpool then refused: 10 dates of GC and one of ZN, from 2011 to 2016. The tape now leaves those
  bars out, and `TapeProof`'s "Source inside session" check reports how many. With more than five, the
  tape is refused, because the halt may be recorded wrongly.

## 0.7.6 (2026-12-31)

### Fixed

- **An ordinary day is a full day again when another contract of the root expired on it.** Before
  November 2015 a catalog often doesn't list the held contract's volume, and 0.7.5 then judged the
  day by the expiring contract, which stopped trading early. `tape build` deleted the tapes of 165
  such dates of ES, NQ, YM, CL, GC, MGC and ZN; build again to get them back.
- **A day whose held contract itself expired is not a full day**, even when other contracts traded
  to 16:00: three dates of M6E.

## 0.7.5 (2026-12-30)

### Fixed

- **Short days before November 2015 are no longer taken for full ones.** CME's status records
  gave no daily open or close until 2015-11-19, so a catalog gave every date with bars a full
  17:00 to 16:00 session. Holidays, early closes and days the history covers only part of had
  tapes. `Catalog` now carries those dates, and `FullDays` leaves them out. Rebuild a catalog
  with `dbnf tape catalog`; `tape build` then deletes their tapes.
- **Ordinary days before November 2015 are no longer left out** because another contract of the
  root expired, or was listed, that day. That had passed over 59 dates of ES, NQ, YM, CL, GC,
  MGC, ZN, 6E and M6E.
- **A session that status recorded as opening seconds late, before November 2015, opens at 17:00**
  when a bar came first. `TapeProof`'s "Source inside session" check refused those tapes.

## 0.7.4 (2026-12-29)

### Added

- **`CatalogDay.HeldId`**, the instrument id the day's held contract traded under.
- **`TapeHeader.Parse` is public**, so a tape's header can be read without loading the tape.

### Fixed

- **A root's first months hold the contract that traded.** Before a root has any volume
  or open interest, `RollSchedule` holds the nearest expiry listed, and it then never went
  back to an earlier one. RTY's March 2018 contract was listed before its September 2017 one,
  so `RTY.v.0` held RTYH18 from July 2017, while RTYU17 and RTYZ17 traded. An earlier contract
  can now replace one that was held before anything traded.
- **A contract CME listed twice is the one that traded.** M6EZ10 has two instrument ids, and
  `Catalog.HeldOn` gave the unused one, so September to December 2010 had no M6E tapes.
- **A tape build no longer passes over a date in silence** when its contract has no bars but
  another contract of the root does, or when the exchange's status closes that contract early
  on a full day: it is refused, with the reason.

## 0.7.3 (2026-12-29)

### Fixed

- **Contracts whose instrument id CME later reused are no longer lost.** CME gives
  an expired contract's id to a new instrument. `DbnArchive.ContractsAsync` kept only
  the last instrument for each id, so 6EZ12 and GCJ19, whose ids later went to spreads,
  and four minor GC months, were missing from it. `RollSchedule` then skipped them, so
  `6E.v.0` held 6EH13 from September to December 2012 and `GC.v.0` held GCM19 in
  February and March 2019, in `dbnf rolls`, continuous exports, the MCP tools and the
  tapes. The list now keeps every contract an id has named. DbnSpool remakes each
  shelved date whose contract the corrected catalog changes.

## 0.7.2 (2026-12-15)

### Fixed

- **Tapes are made for trade dates before November 2015.** Until then, CME kept
  trading after the 16:00 close, to 16:15 or 16:30. A tape ends at 16:00 and leaves
  that trading out, but `TapeProof`'s "Source inside session" check failed on it, so
  DbnSpool left about 1,200 dates unmade for each root traded then. The check now
  reports how many bars were left out after the close, as it does for bars before the open.

## 0.7.1 (2026-12-10)

### Fixed

- **A tape's bar that 16:00 cuts short now ends at 16:00.** From 2015 to 2018, CME
  often stamped the session's close a few milliseconds after 16:00. `Tape.Bars` ended
  that bar at the stamped time, where `BarBuilder` ends it at 16:00, so DbnSpool's
  proof refused those dates' tapes and left them unmade. A session that closed early
  still ends its last bar at the real close.

## 0.7.0 (2026-12-10)

### Added

- **`ExportSummary.PartialTradeDates`** names the trade dates an export left
  out whole because the archive ends partway through their session.

### Fixed

- **An export no longer ends with part of a session.** The archive runs about a
  day behind, so it holds only the first hour or two of the session under way,
  from 17:00 Chicago time to midnight UTC. `dbnf export` and `Exporter` used to
  write those bars as though they were the whole trade date. Now they leave it out and say
  which trade date they left out.

## 0.6.1 (2026-12-02)

### Changed

- **AWS S3 SDK 4.1.3.1.** `DbnSuite.Client` now depends on AWSSDK.S3 4.1.3.1,
  up from 4.1.2. Nothing else in either package changed.

## 0.6.0 (2026-12-02)

### Added

- **Regular hours for ZN, 6E and M6E**, 07:20 to 14:00 Chicago time, so
  `--session rth`, `Window.Rth` and their tapes' RTH marks work for them.

### Fixed

- **A Treasury future's tick value in the catalog.** `CatalogContract.TickValue`
  gave ZN's tick as $1,562.50, 100 times CME's $15.625. A Treasury future is
  priced in points per 100 of its face, and the catalog counted a point as the
  whole $100,000 face. A future on a debt instrument (CFI `FFD…`) sized in the
  currency it is priced in now has a point worth its face over 100. That puts
  right every CBOT Treasury future: ZT, Z3N, ZF, ZN, TN, TWE, ZB and UB, whose
  definitions since 2020 all have that form and now give CME's tick values.
  Every other root keeps the value it had. **Catalogs built before this
  release keep the wrong value for Treasury futures until rebuilt** with
  `dbnf tape catalog <root>`. DbnSpool
  builds a root's catalog again whenever the archive brings it a new day, so
  a tape store's catalogs are right after its first such pass on this release,
  and `dbnf tape pull` then brings them down.

## 0.5.1 (2026-11-23)

### Changed

- Each package has a README of its own on nuget.org, about that package,
  in place of the repository's whole README. Their descriptions use the
  DbnSuite.Client and DbnSuite.Fetch names, and DbnSuite.Fetch's mentions
  its MCP server for AI agents.

## 0.5.0 (2026-11-22)

### Added

- **Keyrings on macOS and Linux.** `dbnf login` keeps the secret key in your
  macOS Keychain, or in your Linux keyring through the Secret Service (GNOME
  Keyring, KWallet), instead of a file. Where there is no keyring, as on a
  server, it still goes in a file only you can read, and `dbnf login` says
  so. Logins saved by earlier versions keep working; log in again to move a
  secret into the keyring. ([#68](https://github.com/squideyes/DbnSuite/issues/68))
- **Native `dbnf` for Intel Macs and ARM Linux:** `osx-x64` and `linux-arm64`
  binaries and NuGet tool packages. ([#69](https://github.com/squideyes/DbnSuite/issues/69))
- **`dbnf mcp`, an MCP server for AI agents.** Add it to Claude Code with
  `claude mcp add dbnf -- dbnf mcp`. It reads the archive your login reads and
  answers facts about it: status, series, coverage, contracts, rolls, the
  trading calendar, tape catalogs and headers, and daily volume.
  `--allow-data` adds `show_records` and `bars`, whose results go to the AI
  model's provider, so it's off unless your Databento agreement allows it.
  `--out <folder>` adds `export`, `pull` and `tape_pull`, which write only
  inside that folder and ask before going over `--max-gb`. They report progress
  as they go, all of it sent before their result. Nothing it offers
  logs in, deletes, builds tapes or spends.
  ([#75](https://github.com/squideyes/DbnSuite/issues/75))
- **`Tape.ReadHeaderAsync`** reads only a tape's header, so a large tape in a
  store costs 192 bytes to describe.

### Changed

- **The cache follows `XDG_CACHE_HOME` on Linux**, when it is set, as
  `$XDG_CACHE_HOME/DbnFetch`. Files cached in `~/.cache/DbnFetch` are
  downloaded again there, or point `--cache` at the old folder.
  ([#70](https://github.com/squideyes/DbnSuite/issues/70))

## 0.4.1 (2026-11-15)

### Changed

- **zstd comes with .NET.** `DbnSuite.Client` compresses and decompresses with
  .NET 11's own zstd, so it no longer depends on ZstdSharp.Port. Its only
  dependencies are the AWS S3 SDK and System.IO.Hashing. A `.dbn.zst` file
  with damaged bytes after its last frame, or cut short partway through one,
  now fails to read instead of reading as a clean end.

## 0.4.0 (2026-11-15)

### Added

- **`RuleCalendar`, a session calendar that knows the future.** A second
  `ISessionCalendar`, in `DbnSuite.Client.Calendars`, beside the catalog-backed
  `SessionCalendar`. It holds an exchange's schedule as rules: the session's
  usual hours, holiday rules that project them into any year, and dated changes
  for what no rule could know. It answers for any date, holidays, early closes
  and late opens included, so a live host can ask about tomorrow.
  `RuleCalendar.CmeUsEquityIndex` is CME's, for ES, MES, NQ, MNQ, YM, MYM, RTY
  and M2K, and reproduces every closure and early close on the tapes from
  2020-01-02 to 2026-11-02. A host loads CME's announcements with
  `RuleCalendar.LoadAnnouncementsAsync` and applies them with `With`, where each
  replaces the projection for its date. RTH is the root's regular hours cut to
  the session, as in `SessionCalendar`. Ported from AlgoSpec.

## 0.3.0 (2026-11-12)

### Breaking

- **New package names.** `DbnClient` is now `DbnSuite.Client` and `DbnFetch` is
  now `DbnSuite.Fetch`, and the namespaces moved with them (`DbnClient.Tape` is
  `DbnSuite.Client.Tape`). The old packages get no more releases. Run
  `dotnet tool uninstall -g DbnFetch`, then `dotnet tool install -g DbnSuite.Fetch`;
  in a project, swap the package and each `using DbnClient.` for
  `using DbnSuite.Client.`. The command is still `dbnf`, and its profiles and
  cache stay where they were.
- **Prices in ticks need a known tick size.** An export with `Prices = Ticks`
  (`--price ticks`) now stops with `Errors.NoTickSize` at the first price of an
  instrument whose definition is missing that day. It used to write that price
  as a decimal, mixing units in one column.
- **A trade date has one tape of each kind, for one contract:** the one that
  traded the most in the previous session (`ES.v.0`; it was open interest,
  `ES.n.0`). Tapes used to be made for every contract. Files are named by root,
  kind and date, as `ES.s1.20261029.tape`, and the header names the contract.
  `TapePaths.For` takes no symbol, `TapeBuilder.BuildAsync` takes no list of
  symbols, `dbnf tape build` has no `--symbol`, and `Catalog.HeldOn` gives a
  date's contract. Delete your tape folder and build again.
- **`TapeSeries`, `SeriesDay` and `SeriesBars` are gone.** Tapes are replayed
  as Monte Carlo runs of whole sessions in a random order, with `SessionSampler`
  and `SessionStream`, which stitches each run into one series as it streams.
  Nothing replays tapes in date order with catalog back-adjustment any more.
- **Tapes are made only for full ETH days:** a session that opened at 17:00
  Chicago time the evening before and closed at 16:00, each within five
  minutes; halts inside it are allowed. Holidays, early closes and late opens
  are left out whole, so every tape day is alike. `SessionCalendar.For` has no
  session for those dates, and `dbnf tape build`,
  `dbnf tape pull` and DbnSpool delete any tape an older version left for one.
- **.NET 11 is required.** DbnClient and DbnFetch target .NET 11 only. Projects
  still on .NET 10 can stay on 0.2.0. ([#45](https://github.com/squideyes/DbnSuite/pull/45))
- **`DbnRecord` is closed:** code outside DbnClient can no longer derive its own
  record types from it. Switches over the record types it decodes no longer need
  a catch-all arm. ([#45](https://github.com/squideyes/DbnSuite/pull/45))
- **Calendar roll days follow each root's convention.** `RollSchedule.BuildAsync`
  takes `int? rollDays` and `ExportRequest.RollDays` is `int?`; null means the
  root's own rule, and a number replaces the rule's days. `dbnf rolls` and
  `dbnf export --roll-days` no longer default to 8.
  ([#34](https://github.com/squideyes/DbnSuite/pull/34))
- **A date holds the same contract whatever span it is asked in.** A continuous
  series now looks back a week before the span to decide its first contract, so
  an export starting a few days after a roll can return a different contract
  than before. ([#33](https://github.com/squideyes/DbnSuite/pull/33))
- **`dbnf` reads dates as `yyyy-MM-dd` only,** whatever the computer's own date
  format, and refuses options that conflict or would be ignored, such as
  `--compress` with Parquet or NinjaTrader output, or `--session` with `--hours`.
  ([#24](https://github.com/squideyes/DbnSuite/pull/24))

### Added

- `BuildReport.Removed`: tapes an earlier build left of a kind this build
  didn't make, now deleted so a date never replays another contract.
  `dbnf tape build` lists them.
- `SessionStream` replays a Monte Carlo run's sessions, whole, in the order a
  `SessionSampler` deals them, loading the next tape while one replays. Each
  `StreamSession.Offset` stitches the run into one unbroken series in ticks,
  for indicators and stats that span sessions, while fills stay on as-traded
  prices. `SessionStream.Days` and `TapePaths.Dates` list the dates a tape
  folder holds.
- `SessionSampler` deals the trade dates of Monte Carlo runs: seeded warm-up
  sessions, then every date once in a random order (`Sampling.Permutation`,
  the default) or dates drawn with replacement (`Sampling.Bootstrap`). The
  same dates, seed and run give the same order on any machine and .NET
  version, and `Fingerprint` tells you when the dates behind a seed changed.
- `Catalog.FullDays`, `Catalog.IsFullDay`, `Catalog.Excluded` (why a date has
  no tapes, such as "its session closed Fri 12:15, not 16:00") and
  `TapePaths.RemoveExcluded`. The proof's new "Full ETH day" check fails any
  tape on a date that isn't one.
- `CalendarRule`: the months a root holds and what its roll counts back from.
  Gold (`GC`, `MGC`) holds February, April, June, August and December and rolls
  8 days before the delivery month begins; other roots roll 8 days before
  expiry as before. ([#34](https://github.com/squideyes/DbnSuite/pull/34))

### Fixed

- A continuous series above rank 0, such as `ES.v.1` or `ES.n.1`, held the
  same contract as rank 0 for about a week after each roll. Each rank now holds
  a contract that expires after the rank below's.
- `--as` exports of a root kept calendar spreads when told to leave them out.
- A tape build no longer leaves an older tape of a kind it didn't make, which
  could hold another contract after the catalog changed a date's contract.
- `SessionStream` stops loading the next tape when a run ends early or is
  cancelled, and always loads it on a background thread.
- A roll's gap takes both settlements from the same session. With no session
  both contracts settled, an adjusted export across that roll is refused with
  `NoSettlement`. ([#36](https://github.com/squideyes/DbnSuite/pull/36))
- The tape proof no longer fails three kinds of correct tape: a contract with
  resting orders but no activity in its session, a quote moved by the 00:00 UTC
  snapshot, and trades at the open or close within the receive clock's lead.
  ([#42](https://github.com/squideyes/DbnSuite/pull/42))
- `dbnf export definition` returned nothing; definitions are now filed by
  receive time. ([#26](https://github.com/squideyes/DbnSuite/pull/26))
- Evening hours, such as `--hours 18:00-23:00` or `Window.Hours(18:00, 23:00)`,
  matched nothing; they now mean the evening the session opens.
  ([#26](https://github.com/squideyes/DbnSuite/pull/26))
- A NinjaTrader export of a whole root, which mixed every contract into one
  file, is refused; a file for a one-digit year (`ESZ9` for 2019) is named for
  the right decade. ([#26](https://github.com/squideyes/DbnSuite/pull/26))
- A cache download that goes silent is given up after five minutes and resumes
  next time, instead of waiting for ever.
  ([#26](https://github.com/squideyes/DbnSuite/pull/26))
- A trade off the tick before the session opens no longer refuses a date's
  tapes. ([#26](https://github.com/squideyes/DbnSuite/pull/26))
- `dbnf tape pull` refuses a key that would write outside `--tapes`.
  ([#24](https://github.com/squideyes/DbnSuite/pull/24))
- `dbnf tape build` and `tape verify` fail on a span the catalog does not reach,
  and `--symbol` takes either contract form in any case; both used to do
  nothing and exit 0. ([#24](https://github.com/squideyes/DbnSuite/pull/24))
- `dbnf` reports ordinary mistakes, such as an unreadable saved login, a damaged
  tape or a skewed clock, as a message instead of a stack trace. Its secrets
  file is created private to its owner off Windows, and `logout` always removes
  the secret. ([#24](https://github.com/squideyes/DbnSuite/pull/24))

## 0.2.0 (2026-11-07)

### Added

- Compact tapes for backtesting: `DbnClient.Tape` and `dbnf tape`.
  ([#16](https://github.com/squideyes/DbnSuite/pull/16))

## 0.1.0 (2026-11-04)

The first release of DbnClient and DbnFetch.
