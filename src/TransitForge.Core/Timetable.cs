namespace TransitForge.Core;

/// <summary>One concrete run of a trip on the query date, with its stop
/// times shifted into query-date seconds (previous-service-day trips that
/// run past midnight get negative-to-small times).</summary>
public sealed record PatternTrip(TripInfo Trip, IReadOnlyList<StopTime> StopTimes, bool FromPreviousDay)
{
    public int FirstDeparture => StopTimes[0].Departure;
}

/// <summary>
/// A route pattern: trips of one route/direction that visit the same stops
/// in the same order. RAPTOR scans patterns, not individual trips, which
/// is what makes it fast on real feeds.
/// </summary>
public sealed class RoutePattern
{
    public required RouteInfo Route { get; init; }
    public required int DirectionId { get; init; }
    public required IReadOnlyList<string> StopIds { get; init; }
    public required IReadOnlyList<PatternTrip> Trips { get; init; }

    /// <summary>Earliest trip departing stop position <paramref name="index"/>
    /// at or after <paramref name="readyAt"/>, or null. Trips are sorted by
    /// first departure and patterns are non-overtaking, so departure order
    /// is the same at every stop and binary search applies.</summary>
    public PatternTrip? EarliestTripAt(int index, int readyAt)
    {
        int lo = 0, hi = Trips.Count - 1, best = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (Trips[mid].StopTimes[index].Departure >= readyAt) { best = mid; hi = mid - 1; }
            else lo = mid + 1;
        }
        return best >= 0 ? Trips[best] : null;
    }
}

/// <summary>
/// The query-date view of a feed: service calendar applied, frequency
/// trips expanded into concrete runs, trips grouped into patterns, and
/// walking-transfer edges precomputed.
/// </summary>
public sealed class Timetable
{
    public required Feed Feed { get; init; }
    public required DateOnly Date { get; init; }
    public required IReadOnlyList<RoutePattern> Patterns { get; init; }
    /// <summary>stopId -> (pattern, stop position) pairs serving it.</summary>
    public required IReadOnlyDictionary<string, List<(RoutePattern Pattern, int Index)>> PatternsByStop { get; init; }
    /// <summary>Same-stop minimum change time from transfers.txt (from == to).</summary>
    public required IReadOnlyDictionary<string, int> MinChangeSeconds { get; init; }
    public int TripCount => Patterns.Sum(p => p.Trips.Count);

    public static Timetable Build(Feed feed, DateOnly date)
    {
        var stopTimesByTrip = feed.StopTimes
            .GroupBy(st => st.TripId)
            .ToDictionary(g => g.Key, g => g.OrderBy(st => st.Sequence).ToList(), StringComparer.Ordinal);
        var frequenciesByTrip = feed.Frequencies
            .GroupBy(f => f.TripId)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var concrete = new List<PatternTrip>();
        // Yesterday's service day matters: its 25:10 departure is 01:10 today.
        foreach (var (serviceDate, shift, previous) in new[]
                 {
                     (date.AddDays(-1), -86400, true),
                     (date, 0, false),
                 })
        {
            foreach (var trip in feed.Trips)
            {
                if (!feed.IsServiceActive(trip.ServiceId, serviceDate)) continue;
                if (!stopTimesByTrip.TryGetValue(trip.Id, out var times) || times.Count < 2) continue;

                if (frequenciesByTrip.TryGetValue(trip.Id, out var frequencies))
                {
                    foreach (var freq in frequencies)
                    {
                        var offsetBase = times[0].Departure;
                        for (var start = freq.Start; start < freq.End; start += freq.HeadwaySeconds)
                        {
                            var delta = start - offsetBase + shift;
                            concrete.Add(new PatternTrip(
                                trip with { Id = $"{trip.Id}@{GtfsTime.FormatService(start)}" },
                                Shift(times, delta), previous));
                        }
                    }
                }
                else
                {
                    concrete.Add(new PatternTrip(trip, Shift(times, shift), previous));
                }
            }
        }

        var patterns = concrete
            .GroupBy(ct => (ct.Trip.RouteId, ct.Trip.DirectionId,
                Stops: string.Join("\u001f", ct.StopTimes.Select(st => st.StopId))))
            .Select(group =>
            {
                var trips = group.OrderBy(ct => ct.FirstDeparture).ToList();
                return new RoutePattern
                {
                    Route = feed.RoutesById[group.Key.RouteId],
                    DirectionId = group.Key.DirectionId,
                    StopIds = trips[0].StopTimes.Select(st => st.StopId).ToList(),
                    Trips = trips,
                };
            })
            .ToList();

        var byStop = new Dictionary<string, List<(RoutePattern, int)>>(StringComparer.Ordinal);
        foreach (var pattern in patterns)
            for (var i = 0; i < pattern.StopIds.Count; i++)
            {
                if (!byStop.TryGetValue(pattern.StopIds[i], out var list))
                    byStop[pattern.StopIds[i]] = list = new List<(RoutePattern, int)>();
                list.Add((pattern, i));
            }

        var minChange = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var rule in feed.Transfers.Where(t => t.FromStopId == t.ToStopId))
            minChange[rule.FromStopId] = Math.Max(
                minChange.GetValueOrDefault(rule.FromStopId), rule.MinSeconds);

        return new Timetable
        {
            Feed = feed,
            Date = date,
            Patterns = patterns,
            PatternsByStop = byStop,
            MinChangeSeconds = minChange,
        };
    }

    private static List<StopTime> Shift(List<StopTime> times, int delta) =>
        delta == 0
            ? times
            : times.Select(st => st with { Arrival = st.Arrival + delta, Departure = st.Departure + delta }).ToList();

    /// <summary>Next departures from a stop at/after a time, soonest first.</summary>
    public IReadOnlyList<Departure> DeparturesFrom(string stopId, int fromSeconds, int windowSeconds, int limit)
    {
        var result = new List<Departure>();
        if (!PatternsByStop.TryGetValue(stopId, out var serving)) return result;
        foreach (var (pattern, index) in serving)
        {
            foreach (var trip in pattern.Trips)
            {
                var stopTime = trip.StopTimes[index];
                if (!stopTime.CanBoard) continue;
                if (stopTime.Departure < fromSeconds) continue;
                if (stopTime.Departure > fromSeconds + windowSeconds) break; // sorted
                result.Add(new Departure(
                    stopTime.Departure, pattern.Route, trip.Trip,
                    trip.Trip.Headsign.Length > 0
                        ? trip.Trip.Headsign
                        : Feed.StopsById[pattern.StopIds[^1]].Name));
            }
        }
        return result.OrderBy(d => d.Time).Take(limit).ToList();
    }
}

public sealed record Departure(int Time, RouteInfo Route, TripInfo Trip, string Headsign);

/// <summary>Great-circle distance used for walking transfers.</summary>
public static class Geo
{
    public static double HaversineMeters(double lat1, double lon1, double lat2, double lon2)
    {
        const double earthRadius = 6_371_000;
        var dLat = DegreesToRadians(lat2 - lat1);
        var dLon = DegreesToRadians(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(DegreesToRadians(lat1)) * Math.Cos(DegreesToRadians(lat2)) *
                Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * earthRadius * Math.Asin(Math.Sqrt(a));
    }

    private static double DegreesToRadians(double degrees) => degrees * Math.PI / 180;
}
