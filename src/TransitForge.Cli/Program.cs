using System.Globalization;
using TransitForge.Core;

namespace TransitForge.Cli;

/// <summary>
/// transitforge — GTFS transit journey planner.
/// Commands: demo | validate | stats | stops | departures | plan.
/// Exit codes: 0 ok, 1 no journey / invalid feed, 2 usage error.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0) return Usage();
            return args[0].ToLowerInvariant() switch
            {
                "demo" => Demo(),
                "validate" => Validate(args[1..]),
                "stats" => Stats(args[1..]),
                "stops" => Stops(args[1..]),
                "departures" => Departures(args[1..]),
                "plan" => Plan(args[1..]),
                "-h" or "--help" or "help" => Usage(),
                _ => Usage($"Unknown command '{args[0]}'"),
            };
        }
        catch (GtfsException ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    private static int Demo()
    {
        var result = SampleFeed.Load();
        var date = new DateOnly(2026, 12, 16);
        var timetable = Timetable.Build(result.Feed, date);
        Console.WriteLine("Demo City network (built in). Fastest University -> Airport after 07:55:");
        Console.WriteLine();
        var journey = Planner.Plan(timetable, "UNI", "AIR", GtfsTime.Parse("07:55:00"));
        Console.WriteLine(journey is null
            ? "No journey found."
            : Reports.FormatJourney(result.Feed, journey));
        Console.WriteLine();
        Console.WriteLine("The direct Crosstown bus (C4) does not arrive until 09:25 —");
        Console.WriteLine("one transfer plus a short walk saves 40 minutes.");
        Console.WriteLine();
        Console.WriteLine(Reports.FormatDepartures(
            result.Feed, "UNI", timetable.DeparturesFrom("UNI", GtfsTime.Parse("07:55:00"), 3600, 10)));
        return 0;
    }

    private static int Validate(string[] args)
    {
        if (args.Length < 1) return Usage("validate needs a feed path");
        var result = GtfsLoader.Load(args[0]);
        foreach (var error in result.Errors) Console.WriteLine($"ERROR   {error}");
        foreach (var warning in result.Warnings) Console.WriteLine($"warning {warning}");
        Console.WriteLine(result.IsValid
            ? $"Feed is valid ({result.Warnings.Count} warning(s))."
            : $"Feed is INVALID: {result.Errors.Count} error(s), {result.Warnings.Count} warning(s).");
        return result.IsValid ? 0 : 1;
    }

    private static int Stats(string[] args)
    {
        if (args.Length < 1) return Usage("stats needs a feed path");
        var (feed, timetable) = LoadAndBuild(args[0], Option(args, "--date"));
        Console.WriteLine(Reports.FormatStats(feed, timetable));
        return 0;
    }

    private static int Stops(string[] args)
    {
        if (args.Length < 1) return Usage("stops needs a feed path");
        var result = LoadValid(args[0]);
        var query = Option(args, "--search") ?? "";
        var matches = result.Feed.SearchStops(query).Take(50).ToList();
        foreach (var stop in matches)
            Console.WriteLine($"{stop.Id,-12} {stop.Name}");
        if (matches.Count == 0) Console.WriteLine("(no stops match)");
        return 0;
    }

    private static int Departures(string[] args)
    {
        if (args.Length < 2) return Usage("departures needs a feed path and a stop id");
        var (feed, timetable) = LoadAndBuild(args[0], Option(args, "--date"));
        var stopId = ResolveStop(feed, args[1]);
        var at = ParseClock(Option(args, "--at") ?? "08:00");
        var window = int.TryParse(Option(args, "--window-minutes"), out var minutes) ? minutes * 60 : 3600;
        var limit = int.TryParse(Option(args, "--limit"), out var parsedLimit) ? parsedLimit : 20;
        Console.WriteLine(Reports.FormatDepartures(
            feed, stopId, timetable.DeparturesFrom(stopId, at, window, limit)));
        return 0;
    }

    private static int Plan(string[] args)
    {
        if (args.Length < 3) return Usage("plan needs a feed path, origin stop and destination stop");
        var (feed, timetable) = LoadAndBuild(args[0], Option(args, "--date"));
        var from = ResolveStop(feed, args[1]);
        var to = ResolveStop(feed, args[2]);
        var at = ParseClock(Option(args, "--at") ?? "08:00");
        var options = new PlanOptions(
            MaxTransfers: int.TryParse(Option(args, "--max-transfers"), out var mt) ? mt : 3,
            WalkRadiusMeters: int.TryParse(Option(args, "--walk-radius"), out var wr) ? wr : 400);
        var journey = Planner.Plan(timetable, from, to, at, options);
        if (journey is null)
        {
            Console.WriteLine($"No journey from {from} to {to} after {GtfsTime.FormatClock(at)}" +
                              $" with at most {options.MaxTransfers} transfer(s).");
            return 1;
        }
        Console.WriteLine(args.Contains("--json")
            ? Reports.JourneyToJson(feed, journey)
            : Reports.FormatJourney(feed, journey));
        return 0;
    }

    private static LoadResult LoadValid(string path)
    {
        var result = GtfsLoader.Load(path);
        if (!result.IsValid)
            throw new GtfsException(
                $"Feed is invalid ({result.Errors.Count} error(s)); run 'validate' for details. First: {result.Errors[0]}");
        return result;
    }

    private static (Feed, Timetable) LoadAndBuild(string path, string? dateText)
    {
        var result = LoadValid(path);
        var date = dateText is null
            ? DateOnly.FromDateTime(DateTime.Today)
            : DateOnly.ParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        return (result.Feed, Timetable.Build(result.Feed, date));
    }

    /// <summary>Accept a stop id, or a unique name fragment ("airport").</summary>
    private static string ResolveStop(Feed feed, string text)
    {
        if (feed.StopsById.ContainsKey(text)) return text;
        var matches = feed.SearchStops(text).ToList();
        return matches.Count switch
        {
            1 => matches[0].Id,
            0 => throw new GtfsException($"No stop matches '{text}'"),
            _ => throw new GtfsException(
                $"'{text}' matches {matches.Count} stops ({string.Join(", ", matches.Take(5).Select(s => s.Id))}); use a stop id"),
        };
    }

    private static int ParseClock(string text)
    {
        var normalized = text.Count(c => c == ':') == 1 ? text + ":00" : text;
        if (GtfsTime.TryParse(normalized, out var seconds)) return seconds;
        throw new GtfsException($"Invalid time '{text}' (expected HH:MM)");
    }

    private static string? Option(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static int Usage(string? problem = null)
    {
        if (problem is not null) Console.Error.WriteLine($"error: {problem}");
        Console.WriteLine("""
            transitforge — GTFS transit journey planner (RAPTOR routing)

            Usage:
              transitforge demo
              transitforge validate   <feed-dir-or-zip>
              transitforge stats      <feed> [--date yyyy-MM-dd]
              transitforge stops      <feed> [--search text]
              transitforge departures <feed> <stop> [--at HH:MM] [--date yyyy-MM-dd]
                                                    [--window-minutes N] [--limit N]
              transitforge plan       <feed> <from-stop> <to-stop> [--at HH:MM]
                                                    [--date yyyy-MM-dd] [--max-transfers N]
                                                    [--walk-radius M] [--json]

            Stops may be given as ids or unique name fragments.
            A sample feed ships in samples/demo-feed/.
            """);
        return problem is null ? 0 : 2;
    }
}
