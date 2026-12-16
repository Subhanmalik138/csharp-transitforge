# TransitForge — GTFS Transit Journey Planner

TransitForge reads a [GTFS](https://gtfs.org/schedule/) transit feed (the
format every major agency publishes: stops, routes, trips, stop times,
service calendars) and answers the question riders actually ask: *what is
the fastest way from A to B after 08:00, and where do I change?*

Routing uses **RAPTOR** (Round-Based Public Transit Routing), the algorithm
behind several production journey planners. Instead of building a huge
time-expanded graph, each round scans the route patterns serving stops
reached in the previous round; round *k* holds the earliest arrival
everywhere using at most *k* rides. Walking transfers between nearby stops
are relaxed after every round.

Zero third-party dependencies — CSV parsing, zip reading, JSON output and
the router are all hand-rolled on the .NET 8 base class library.

## Quick start

```bash
dotnet run --project src/TransitForge.Cli -- demo
```

```
Demo City network (built in). Fastest University -> Airport after 07:55:

08:00 -> 08:45  (45 min, 1 transfer)
  08:00  M1 towards Central Station  University -> Central Station  (3 stops, arrive 08:12)
  08:12  walk 245 m  Central Station -> Central Express Stop  (arrive 08:14)
  08:17  X9 towards Airport  Central Express Stop -> Airport  (3 stops, arrive 08:45)
```

The direct Crosstown bus arrives 09:25 — one transfer plus a short walk
saves 40 minutes. That trade-off is exactly what the router is for.

## Commands

```bash
# Check a feed (directory of .txt files, or the .zip an agency publishes)
transitforge validate   <feed>
transitforge stats      <feed> [--date yyyy-MM-dd]
transitforge stops      <feed> [--search text]
transitforge departures <feed> <stop> [--at HH:MM] [--window-minutes N] [--limit N]
transitforge plan       <feed> <from> <to> [--at HH:MM] [--date yyyy-MM-dd]
                        [--max-transfers N] [--walk-radius M] [--json]
```

Stops can be ids or unique name fragments (`plan feed university airport`).
A sample feed ships in [`samples/demo-feed/`](samples/demo-feed/):

```bash
dotnet run --project src/TransitForge.Cli -- plan samples/demo-feed UNI AIR --at 07:55 --date 2026-12-16
```

Exit codes: `0` success, `1` invalid feed / no journey, `2` usage error —
so `validate` and `plan` drop straight into CI checks for feed publishers.

## What it handles

- **Real GTFS semantics** — service calendars with `calendar_dates`
  exceptions (holidays, special events), times past midnight (`25:10:00`
  is 01:10 on the next clock day, and yesterday's night bus is found when
  you plan at 00:55), `frequencies.txt` headway service expanded into
  concrete runs, `pickup_type`/`drop_off_type` boarding restrictions, and
  `transfers.txt` minimum change times.
- **Walking transfers** — every pair of stops within the walk radius
  (default 400 m, haversine distance, grid-bucketed so pair search stays
  near-linear on city-scale feeds) plus explicit `transfers.txt` pairs.
- **Validation with locations** — duplicate ids, dangling references,
  backwards stop times, duplicate stop sequences and out-of-range
  coordinates are reported with `file:line`, all in one pass, instead of
  dying on the first problem. Unserved stops and similar smells are
  warnings, not errors.
- **Departure boards** — next departures from a stop in a time window,
  with route and headsign.

## Design decisions

- **Patterns, not trips.** Trips of a route/direction visiting the same
  stops are grouped into a *route pattern*; RAPTOR scans patterns and
  binary-searches the earliest catchable trip at each stop. Memory is
  proportional to stops × rounds, not to the number of stop events.
- **Journey reconstruction without parent tables.** Each search state
  carries the leg chain that produced it, so the winning journey is read
  straight off the destination state — including merged consecutive walks.
- **Minimum change time only after a ride.** Arriving on foot or starting
  at the origin needs no buffer; changing vehicles at the same stop uses
  `transfers.txt` when present, else a 2-minute default. This is the
  difference between "connection exists on paper" and one a rider can make.
- **Errors are data.** The loader never throws on bad feed content; it
  returns every error and warning so `validate` is useful on feeds you
  don't control.

## Project layout

```
src/TransitForge.Core/   Models, Csv, Loader, Timetable, Planner, Reports, SampleFeed
src/TransitForge.Cli/    Command-line shell (demo/validate/stats/stops/departures/plan)
tests/TransitForge.Tests/ xUnit suite (37 tests)
samples/demo-feed/       The demo network as GTFS text files
```

## Tests

```bash
dotnet test
```

The suite covers CSV quoting and column reordering, past-midnight times,
calendar exceptions, zip loading, validation errors with line numbers,
transfer-vs-direct trade-offs, missed connections from minimum change
times, walking transfers (and disabling them), previous-service-day night
buses, boarding restrictions, headway expansion, and the demo journey.

## Limitations

- Earliest arrival only: no Pareto set of (arrival, transfers, walking)
  alternatives, and no real-time updates (GTFS-Realtime).
- Patterns assume non-overtaking trips (true for almost all scheduled
  service); an overtaking trip can make a later departure look worse than
  it is.
- Walking is straight-line between stops, not street-network routing.

## License

MIT — see [LICENSE](LICENSE).
