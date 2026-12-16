using System.Text;
using System.Text.Json;

namespace TransitForge.Core;

/// <summary>Human-readable and JSON rendering of plans, departure boards
/// and feed statistics. Kept in Core so the CLI stays a thin shell.</summary>
public static class Reports
{
    public static string FormatJourney(Feed feed, Journey journey)
    {
        var sb = new StringBuilder();
        sb.AppendLine(
            $"{GtfsTime.FormatClock(journey.Departure)} -> {GtfsTime.FormatClock(journey.Arrival)}" +
            $"  ({GtfsTime.FormatDuration(journey.DurationSeconds)}, " +
            $"{journey.Transfers} transfer{(journey.Transfers == 1 ? "" : "s")})");
        foreach (var leg in journey.Legs)
        {
            var from = feed.StopsById[leg.FromStopId].Name;
            var to = feed.StopsById[leg.ToStopId].Name;
            if (leg.IsWalk)
            {
                sb.AppendLine(
                    $"  {GtfsTime.FormatClock(leg.Departure)}  walk {leg.WalkMeters} m" +
                    $"  {from} -> {to}  (arrive {GtfsTime.FormatClock(leg.Arrival)})");
            }
            else
            {
                sb.AppendLine(
                    $"  {GtfsTime.FormatClock(leg.Departure)}  {leg.Route!.DisplayName}" +
                    $" towards {leg.Trip!.Headsign}  {from} -> {to}" +
                    $"  ({leg.StopsRidden} stop{(leg.StopsRidden == 1 ? "" : "s")}," +
                    $" arrive {GtfsTime.FormatClock(leg.Arrival)})");
            }
        }
        return sb.ToString().TrimEnd();
    }

    public static string JourneyToJson(Feed feed, Journey journey) =>
        JsonSerializer.Serialize(new
        {
            departure = GtfsTime.FormatService(journey.Departure),
            arrival = GtfsTime.FormatService(journey.Arrival),
            durationSeconds = journey.DurationSeconds,
            transfers = journey.Transfers,
            legs = journey.Legs.Select(leg => new
            {
                mode = leg.IsWalk ? "walk" : "ride",
                fromStopId = leg.FromStopId,
                fromStopName = feed.StopsById[leg.FromStopId].Name,
                toStopId = leg.ToStopId,
                toStopName = feed.StopsById[leg.ToStopId].Name,
                departure = GtfsTime.FormatService(leg.Departure),
                arrival = GtfsTime.FormatService(leg.Arrival),
                route = leg.Route?.DisplayName,
                tripId = leg.Trip?.Id,
                stopsRidden = leg.IsWalk ? (int?)null : leg.StopsRidden,
                walkMeters = leg.IsWalk ? leg.WalkMeters : (int?)null,
            }),
        }, new JsonSerializerOptions { WriteIndented = true });

    public static string FormatDepartures(Feed feed, string stopId, IReadOnlyList<Departure> departures)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Departures from {feed.StopsById[stopId].Name} ({stopId})");
        if (departures.Count == 0) sb.AppendLine("  (none in the requested window)");
        foreach (var departure in departures)
            sb.AppendLine(
                $"  {GtfsTime.FormatClock(departure.Time)}  {departure.Route.DisplayName,-6}" +
                $" towards {departure.Headsign}");
        return sb.ToString().TrimEnd();
    }

    public static string FormatStats(Feed feed, Timetable? timetable = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Stops:       {feed.Stops.Count}");
        sb.AppendLine($"Routes:      {feed.Routes.Count}");
        sb.AppendLine($"Trips:       {feed.Trips.Count}");
        sb.AppendLine($"Stop times:  {feed.StopTimes.Count}");
        sb.AppendLine($"Services:    {feed.Calendars.Count} calendar(s), {feed.Exceptions.Count} exception(s)");
        sb.AppendLine($"Transfers:   {feed.Transfers.Count} rule(s)");
        sb.AppendLine($"Frequencies: {feed.Frequencies.Count} headway rule(s)");
        if (timetable is not null)
        {
            sb.AppendLine($"On {timetable.Date:yyyy-MM-dd}: {timetable.TripCount} trip(s)" +
                          $" in {timetable.Patterns.Count} route pattern(s)" +
                          " (incl. previous service day past midnight)");
        }
        return sb.ToString().TrimEnd();
    }
}
