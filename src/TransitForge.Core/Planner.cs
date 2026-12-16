namespace TransitForge.Core;

public sealed record PlanOptions(
    int MaxTransfers = 3,
    int WalkRadiusMeters = 400,
    double WalkSpeedMetersPerSecond = 1.4,
    int DefaultMinChangeSeconds = 120);

/// <summary>One leg of a journey: a ride on one trip, or a walk between stops.</summary>
public sealed record Leg(
    bool IsWalk,
    string FromStopId, string ToStopId,
    int Departure, int Arrival,
    RouteInfo? Route = null, TripInfo? Trip = null,
    int StopsRidden = 0, int WalkMeters = 0);

public sealed record Journey(IReadOnlyList<Leg> Legs, int Departure, int Arrival)
{
    public int RideLegs => Legs.Count(l => !l.IsWalk);
    public int Transfers => Math.Max(0, RideLegs - 1);
    public int DurationSeconds => Arrival - Departure;
}

/// <summary>
/// Earliest-arrival journey planning with RAPTOR (Round-Based Public
/// Transit Routing, Delling et al. 2012). Each round adds one ride:
/// round k holds the earliest arrival at every stop using at most k
/// rides. A round scans only the route patterns serving stops improved
/// in the previous round, then relaxes walking transfers ("footpaths")
/// to a fixed point. Unlike time-expanded Dijkstra there is no event
/// graph to build, so memory stays proportional to stops x rounds.
/// </summary>
public static class Planner
{
    /// <summary>Search state at a stop: earliest arrival plus the leg chain
    /// that produced it, so journeys reconstruct without parent tables.</summary>
    private sealed record Node(int Time, Leg? Leg, Node? Previous, bool ArrivedByWalk);

    public static Journey? Plan(
        Timetable timetable, string fromStopId, string toStopId,
        int departAfterSeconds, PlanOptions? options = null)
    {
        options ??= new PlanOptions();
        var feed = timetable.Feed;
        if (!feed.StopsById.ContainsKey(fromStopId))
            throw new GtfsException($"Unknown origin stop '{fromStopId}'");
        if (!feed.StopsById.ContainsKey(toStopId))
            throw new GtfsException($"Unknown destination stop '{toStopId}'");
        if (fromStopId == toStopId)
            return new Journey([], departAfterSeconds, departAfterSeconds);

        var footpaths = BuildFootpaths(timetable, options);

        // Round 0: at the origin, plus everywhere reachable on foot.
        var best = new Dictionary<string, Node>(StringComparer.Ordinal);
        var previousRound = new Dictionary<string, Node>(StringComparer.Ordinal)
        {
            [fromStopId] = new Node(departAfterSeconds, null, null, false),
        };
        RelaxFootpaths(previousRound, footpaths, best);
        foreach (var (stop, node) in previousRound) best[stop] = node;

        var marked = new HashSet<string>(previousRound.Keys, StringComparer.Ordinal);

        for (var round = 1; round <= options.MaxTransfers + 1 && marked.Count > 0; round++)
        {
            var currentRound = new Dictionary<string, Node>(StringComparer.Ordinal);

            // Patterns serving a marked stop, each scanned from its
            // earliest marked position.
            var toScan = new Dictionary<RoutePattern, int>();
            foreach (var stop in marked)
            {
                if (!timetable.PatternsByStop.TryGetValue(stop, out var serving)) continue;
                foreach (var (pattern, index) in serving)
                    if (!toScan.TryGetValue(pattern, out var earliest) || index < earliest)
                        toScan[pattern] = index;
            }

            foreach (var (pattern, startIndex) in toScan)
                ScanPattern(timetable, pattern, startIndex, previousRound, best, currentRound, options);

            // Walking after alighting belongs to the same round.
            RelaxFootpaths(currentRound, footpaths, best);

            marked.Clear();
            foreach (var (stop, node) in currentRound)
            {
                if (!best.TryGetValue(stop, out var known) || node.Time < known.Time)
                {
                    best[stop] = node;
                    marked.Add(stop);
                }
            }
            // Stops improved only by walking still seed the next round.
            previousRound = currentRound;
            // Boarding in the next round may also start from stops reached
            // in earlier rounds at their best time; merge so a later round
            // never loses an earlier arrival.
            foreach (var (stop, node) in best)
                if (!previousRound.TryGetValue(stop, out var existing) || node.Time < existing.Time)
                    previousRound[stop] = node;
        }

        return best.TryGetValue(toStopId, out var destination) && destination.Leg is not null
            ? ToJourney(destination, departAfterSeconds)
            : null;
    }

    private static void ScanPattern(
        Timetable timetable, RoutePattern pattern, int startIndex,
        Dictionary<string, Node> previousRound, Dictionary<string, Node> best,
        Dictionary<string, Node> currentRound, PlanOptions options)
    {
        PatternTrip? aboard = null;
        string? boardStop = null;
        Node? boardNode = null;
        var boardIndex = -1;

        for (var i = startIndex; i < pattern.StopIds.Count; i++)
        {
            var stopId = pattern.StopIds[i];

            // Alight: riding the current trip may improve this stop.
            if (aboard is not null && boardNode is not null && boardStop is not null)
            {
                var stopTime = aboard.StopTimes[i];
                if (stopTime.CanAlight &&
                    (!best.TryGetValue(stopId, out var known) || stopTime.Arrival < known.Time) &&
                    (!currentRound.TryGetValue(stopId, out var inRound) || stopTime.Arrival < inRound.Time))
                {
                    var leg = new Leg(
                        IsWalk: false, boardStop, stopId,
                        aboard.StopTimes[boardIndex].Departure, stopTime.Arrival,
                        pattern.Route, aboard.Trip, StopsRidden: i - boardIndex);
                    currentRound[stopId] = new Node(stopTime.Arrival, leg, boardNode, false);
                }
            }

            // Board: if last round reached this stop, catch the earliest
            // trip from here; switch only if it leaves sooner than the
            // trip we are already riding (standard RAPTOR rule).
            if (i == pattern.StopIds.Count - 1) continue;
            if (!previousRound.TryGetValue(stopId, out var reached)) continue;
            var minChange = reached.Leg is { IsWalk: false }
                ? timetable.MinChangeSeconds.GetValueOrDefault(stopId, options.DefaultMinChangeSeconds)
                : 0;
            var candidate = pattern.EarliestTripAt(i, reached.Time + minChange);
            if (candidate is null || !candidate.StopTimes[i].CanBoard) continue;
            if (aboard is not null &&
                candidate.StopTimes[i].Departure >= aboard.StopTimes[i].Departure)
                continue;
            aboard = candidate;
            boardStop = stopId;
            boardNode = reached;
            boardIndex = i;
        }
    }

    /// <summary>Walking edges: explicit transfers.txt pairs plus every pair
    /// of stops within the walk radius. Explicit minimum times win when
    /// they are longer than the walk itself.</summary>
    private static Dictionary<string, List<(string To, int Seconds, int Meters)>> BuildFootpaths(
        Timetable timetable, PlanOptions options)
    {
        var edges = new Dictionary<string, Dictionary<string, (int Seconds, int Meters)>>(StringComparer.Ordinal);

        void AddEdge(string from, string to, int seconds, int meters)
        {
            if (from == to) return;
            if (!edges.TryGetValue(from, out var map))
                edges[from] = map = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
            if (!map.TryGetValue(to, out var existing) || seconds > existing.Seconds)
                map[to] = (Math.Max(seconds, existing.Seconds), Math.Max(meters, existing.Meters));
        }

        var located = timetable.Feed.Stops
            .Where(s => s.Latitude is not null && s.Longitude is not null).ToList();
        // Grid-bucket by ~walk-radius cells so pair search stays near-linear
        // on city-scale feeds instead of O(stops^2).
        var cellDegrees = Math.Max(options.WalkRadiusMeters, 50) / 111_320.0;
        var grid = new Dictionary<(long, long), List<Stop>>();
        foreach (var stop in located)
        {
            var key = ((long)Math.Floor(stop.Latitude!.Value / cellDegrees),
                       (long)Math.Floor(stop.Longitude!.Value / cellDegrees));
            if (!grid.TryGetValue(key, out var bucket)) grid[key] = bucket = new List<Stop>();
            bucket.Add(stop);
        }
        foreach (var stop in located)
        {
            var cellLat = (long)Math.Floor(stop.Latitude!.Value / cellDegrees);
            var cellLon = (long)Math.Floor(stop.Longitude!.Value / cellDegrees);
            for (var dLat = -1; dLat <= 1; dLat++)
            for (var dLon = -1; dLon <= 1; dLon++)
            {
                if (!grid.TryGetValue((cellLat + dLat, cellLon + dLon), out var bucket)) continue;
                foreach (var other in bucket)
                {
                    if (other.Id == stop.Id) continue;
                    var meters = Geo.HaversineMeters(
                        stop.Latitude!.Value, stop.Longitude!.Value,
                        other.Latitude!.Value, other.Longitude!.Value);
                    if (meters > options.WalkRadiusMeters) continue;
                    var seconds = (int)Math.Ceiling(meters / options.WalkSpeedMetersPerSecond);
                    AddEdge(stop.Id, other.Id, seconds, (int)Math.Round(meters));
                }
            }
        }

        foreach (var rule in timetable.Feed.Transfers.Where(t => t.FromStopId != t.ToStopId))
        {
            var from = timetable.Feed.StopsById.GetValueOrDefault(rule.FromStopId);
            var to = timetable.Feed.StopsById.GetValueOrDefault(rule.ToStopId);
            var meters = from?.Latitude is not null && to?.Latitude is not null
                ? (int)Math.Round(Geo.HaversineMeters(
                    from.Latitude.Value, from.Longitude!.Value, to.Latitude.Value, to.Longitude!.Value))
                : 0;
            var walkSeconds = meters > 0
                ? (int)Math.Ceiling(meters / options.WalkSpeedMetersPerSecond)
                : rule.MinSeconds;
            AddEdge(rule.FromStopId, rule.ToStopId, Math.Max(walkSeconds, rule.MinSeconds), meters);
        }

        return edges.ToDictionary(
            kv => kv.Key,
            kv => kv.Value.Select(e => (e.Key, e.Value.Seconds, e.Value.Meters)).ToList(),
            StringComparer.Ordinal);
    }

    /// <summary>Propagate walking improvements inside one round until no
    /// stop improves (a small Dijkstra over the footpath graph).</summary>
    private static void RelaxFootpaths(
        Dictionary<string, Node> round,
        Dictionary<string, List<(string To, int Seconds, int Meters)>> footpaths,
        Dictionary<string, Node> best)
    {
        var queue = new PriorityQueue<string, int>();
        foreach (var (stop, node) in round) queue.Enqueue(stop, node.Time);
        while (queue.TryDequeue(out var stop, out var time))
        {
            if (!round.TryGetValue(stop, out var node) || node.Time != time) continue;
            if (!footpaths.TryGetValue(stop, out var edges)) continue;
            foreach (var (to, seconds, meters) in edges)
            {
                var arrival = time + seconds;
                if (round.TryGetValue(to, out var inRound) && inRound.Time <= arrival) continue;
                if (best.TryGetValue(to, out var known) && known.Time <= arrival &&
                    !round.ContainsKey(to))
                    continue;
                var leg = new Leg(true, stop, to, time, arrival, WalkMeters: meters);
                round[to] = new Node(arrival, leg, node, ArrivedByWalk: true);
                queue.Enqueue(to, arrival);
            }
        }
    }

    private static Journey ToJourney(Node destination, int departAfterSeconds)
    {
        var legs = new List<Leg>();
        for (var node = destination; node?.Leg is not null; node = node.Previous)
            legs.Add(node.Leg);
        legs.Reverse();
        // Merge consecutive walks (footpath chains) into one leg.
        var merged = new List<Leg>();
        foreach (var leg in legs)
        {
            if (leg.IsWalk && merged.Count > 0 && merged[^1].IsWalk &&
                merged[^1].ToStopId == leg.FromStopId)
            {
                var prev = merged[^1];
                merged[^1] = prev with
                {
                    ToStopId = leg.ToStopId,
                    Arrival = leg.Arrival,
                    WalkMeters = prev.WalkMeters + leg.WalkMeters,
                };
            }
            else merged.Add(leg);
        }
        var departure = merged.Count > 0 ? merged[0].Departure : departAfterSeconds;
        return new Journey(merged, departure, destination.Time);
    }
}
