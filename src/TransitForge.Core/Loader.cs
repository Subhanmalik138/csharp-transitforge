using System.Globalization;
using System.IO.Compression;

namespace TransitForge.Core;

/// <summary>
/// Loads a GTFS feed from a directory of .txt files or a .zip archive
/// (the format agencies publish). Parsing never throws on bad data:
/// problems are collected with file:line locations so `validate` can
/// report every issue in one pass instead of dying on the first.
/// </summary>
public static class GtfsLoader
{
    private static readonly string[] RequiredFiles = ["stops.txt", "routes.txt", "trips.txt", "stop_times.txt"];

    public static LoadResult Load(string path)
    {
        if (Directory.Exists(path)) return LoadFrom(name =>
        {
            var file = Path.Combine(path, name);
            return File.Exists(file) ? File.ReadAllText(file) : null;
        });
        if (File.Exists(path))
        {
            using var archive = ZipFile.OpenRead(path);
            var entries = archive.Entries.ToDictionary(
                e => Path.GetFileName(e.FullName), e => e, StringComparer.OrdinalIgnoreCase);
            return LoadFrom(name =>
            {
                if (!entries.TryGetValue(name, out var entry)) return null;
                using var reader = new StreamReader(entry.Open());
                return reader.ReadToEnd();
            });
        }
        throw new GtfsException($"Feed not found: {path} (expected a GTFS directory or .zip file)");
    }

    /// <summary>Load from an in-memory file provider; used by tests and the demo feed.</summary>
    public static LoadResult LoadFrom(Func<string, string?> readFile)
    {
        var feed = new Feed();
        var errors = new List<string>();
        var warnings = new List<string>();

        foreach (var required in RequiredFiles)
            if (readFile(required) is null)
                errors.Add($"{required}: required file is missing");
        if (readFile("calendar.txt") is null && readFile("calendar_dates.txt") is null)
            errors.Add("calendar.txt: a feed needs calendar.txt and/or calendar_dates.txt");
        if (errors.Count > 0) return new LoadResult(feed, errors, warnings);

        ParseStops(readFile("stops.txt")!, feed, errors, warnings);
        ParseRoutes(readFile("routes.txt")!, feed, errors);
        ParseCalendars(readFile("calendar.txt"), readFile("calendar_dates.txt"), feed, errors);
        ParseTrips(readFile("trips.txt")!, feed, errors, warnings);
        ParseStopTimes(readFile("stop_times.txt")!, feed, errors, warnings);
        ParseTransfers(readFile("transfers.txt"), feed, errors, warnings);
        ParseFrequencies(readFile("frequencies.txt"), feed, errors, warnings);
        ValidateReferences(feed, errors, warnings);
        return new LoadResult(feed, errors, warnings);
    }

    private static void ParseStops(string text, Feed feed, List<string> errors, List<string> warnings)
    {
        foreach (var row in Csv.Parse(text))
        {
            var id = row.Get("stop_id");
            if (id.Length == 0) { errors.Add($"stops.txt:{row.Line}: missing stop_id"); continue; }
            if (feed.StopsById.ContainsKey(id)) { errors.Add($"stops.txt:{row.Line}: duplicate stop_id '{id}'"); continue; }
            double? lat = ParseDouble(row.Get("stop_lat"), "stops.txt", row.Line, "stop_lat", errors);
            double? lon = ParseDouble(row.Get("stop_lon"), "stops.txt", row.Line, "stop_lon", errors);
            if (lat is < -90 or > 90) errors.Add($"stops.txt:{row.Line}: stop_lat {lat} out of range");
            if (lon is < -180 or > 180) errors.Add($"stops.txt:{row.Line}: stop_lon {lon} out of range");
            var name = row.Get("stop_name");
            if (name.Length == 0) warnings.Add($"stops.txt:{row.Line}: stop '{id}' has no stop_name");
            var stop = new Stop(id, name.Length > 0 ? name : id, lat, lon);
            feed.Stops.Add(stop);
            feed.StopsById[id] = stop;
        }
        if (feed.Stops.Count == 0) errors.Add("stops.txt: no stops defined");
    }

    private static void ParseRoutes(string text, Feed feed, List<string> errors)
    {
        foreach (var row in Csv.Parse(text))
        {
            var id = row.Get("route_id");
            if (id.Length == 0) { errors.Add($"routes.txt:{row.Line}: missing route_id"); continue; }
            if (feed.RoutesById.ContainsKey(id)) { errors.Add($"routes.txt:{row.Line}: duplicate route_id '{id}'"); continue; }
            var type = 3;
            if (row.Has("route_type") && !int.TryParse(row.Get("route_type"), out type))
                errors.Add($"routes.txt:{row.Line}: route_type '{row.Get("route_type")}' is not a number");
            var route = new RouteInfo(id, row.Get("route_short_name"), row.Get("route_long_name"), type);
            feed.Routes.Add(route);
            feed.RoutesById[id] = route;
        }
    }

    private static void ParseCalendars(string? calendar, string? calendarDates, Feed feed, List<string> errors)
    {
        string[] dayColumns = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];
        if (calendar is not null)
        {
            foreach (var row in Csv.Parse(calendar))
            {
                var id = row.Get("service_id");
                if (id.Length == 0) { errors.Add($"calendar.txt:{row.Line}: missing service_id"); continue; }
                var days = dayColumns.Select(c => row.Get(c) == "1").ToArray();
                if (!TryParseDate(row.Get("start_date"), out var start) ||
                    !TryParseDate(row.Get("end_date"), out var end))
                {
                    errors.Add($"calendar.txt:{row.Line}: start_date/end_date must be YYYYMMDD");
                    continue;
                }
                if (end < start) errors.Add($"calendar.txt:{row.Line}: end_date is before start_date for '{id}'");
                feed.Calendars.Add(new ServiceCalendar(id, days, start, end));
            }
        }
        if (calendarDates is not null)
        {
            foreach (var row in Csv.Parse(calendarDates))
            {
                var id = row.Get("service_id");
                if (!TryParseDate(row.Get("date"), out var date) ||
                    !int.TryParse(row.Get("exception_type"), out var type) || type is not (1 or 2))
                {
                    errors.Add($"calendar_dates.txt:{row.Line}: expected service_id, date YYYYMMDD, exception_type 1 or 2");
                    continue;
                }
                feed.Exceptions.Add(new ServiceException(id, date, type));
            }
        }
    }

    private static void ParseTrips(string text, Feed feed, List<string> errors, List<string> warnings)
    {
        var knownServices = feed.Calendars.Select(c => c.ServiceId)
            .Concat(feed.Exceptions.Select(e => e.ServiceId)).ToHashSet(StringComparer.Ordinal);
        foreach (var row in Csv.Parse(text))
        {
            var id = row.Get("trip_id");
            if (id.Length == 0) { errors.Add($"trips.txt:{row.Line}: missing trip_id"); continue; }
            if (feed.TripsById.ContainsKey(id)) { errors.Add($"trips.txt:{row.Line}: duplicate trip_id '{id}'"); continue; }
            var routeId = row.Get("route_id");
            if (!feed.RoutesById.ContainsKey(routeId))
                errors.Add($"trips.txt:{row.Line}: trip '{id}' references unknown route_id '{routeId}'");
            var serviceId = row.Get("service_id");
            if (!knownServices.Contains(serviceId))
                warnings.Add($"trips.txt:{row.Line}: trip '{id}' uses service_id '{serviceId}' with no calendar entry");
            int.TryParse(row.Get("direction_id"), out var direction);
            var trip = new TripInfo(id, routeId, serviceId, direction, row.Get("trip_headsign"));
            feed.Trips.Add(trip);
            feed.TripsById[id] = trip;
        }
    }

    private static void ParseStopTimes(string text, Feed feed, List<string> errors, List<string> warnings)
    {
        var seen = new HashSet<(string, int)>();
        foreach (var row in Csv.Parse(text))
        {
            var tripId = row.Get("trip_id");
            var stopId = row.Get("stop_id");
            if (!int.TryParse(row.Get("stop_sequence"), out var sequence))
            {
                errors.Add($"stop_times.txt:{row.Line}: stop_sequence '{row.Get("stop_sequence")}' is not a number");
                continue;
            }
            if (!GtfsTime.TryParse(row.Get("arrival_time"), out var arrival) ||
                !GtfsTime.TryParse(row.Get("departure_time"), out var departure))
            {
                errors.Add($"stop_times.txt:{row.Line}: arrival_time/departure_time must be HH:MM:SS");
                continue;
            }
            if (departure < arrival)
                errors.Add($"stop_times.txt:{row.Line}: departure before arrival for trip '{tripId}' at '{stopId}'");
            if (!seen.Add((tripId, sequence)))
                errors.Add($"stop_times.txt:{row.Line}: duplicate stop_sequence {sequence} in trip '{tripId}'");
            int.TryParse(row.Get("pickup_type"), out var pickup);
            int.TryParse(row.Get("drop_off_type"), out var dropOff);
            feed.StopTimes.Add(new StopTime(tripId, stopId, sequence, arrival, departure, pickup, dropOff));
        }

        foreach (var group in feed.StopTimes.GroupBy(st => st.TripId))
        {
            var ordered = group.OrderBy(st => st.Sequence).ToList();
            for (var i = 1; i < ordered.Count; i++)
                if (ordered[i].Arrival < ordered[i - 1].Departure)
                    errors.Add($"stop_times.txt: trip '{group.Key}' goes backwards in time at sequence {ordered[i].Sequence}");
            if (ordered.Count < 2)
                warnings.Add($"stop_times.txt: trip '{group.Key}' visits fewer than 2 stops");
        }
    }

    private static void ParseTransfers(string? text, Feed feed, List<string> errors, List<string> warnings)
    {
        if (text is null) return;
        foreach (var row in Csv.Parse(text))
        {
            var from = row.Get("from_stop_id");
            var to = row.Get("to_stop_id");
            int.TryParse(row.Get("min_transfer_time"), out var minSeconds);
            if (minSeconds < 0)
            {
                errors.Add($"transfers.txt:{row.Line}: min_transfer_time cannot be negative");
                continue;
            }
            if (!feed.StopsById.ContainsKey(from) || !feed.StopsById.ContainsKey(to))
                warnings.Add($"transfers.txt:{row.Line}: transfer references unknown stop '{from}' -> '{to}'");
            feed.Transfers.Add(new TransferRule(from, to, minSeconds));
        }
    }

    private static void ParseFrequencies(string? text, Feed feed, List<string> errors, List<string> warnings)
    {
        if (text is null) return;
        foreach (var row in Csv.Parse(text))
        {
            var tripId = row.Get("trip_id");
            if (!GtfsTime.TryParse(row.Get("start_time"), out var start) ||
                !GtfsTime.TryParse(row.Get("end_time"), out var end) ||
                !int.TryParse(row.Get("headway_secs"), out var headway) || headway <= 0)
            {
                errors.Add($"frequencies.txt:{row.Line}: expected start_time, end_time, positive headway_secs");
                continue;
            }
            if (!feed.TripsById.ContainsKey(tripId))
                warnings.Add($"frequencies.txt:{row.Line}: frequency for unknown trip '{tripId}'");
            feed.Frequencies.Add(new Frequency(tripId, start, end, headway));
        }
    }

    private static void ValidateReferences(Feed feed, List<string> errors, List<string> warnings)
    {
        foreach (var st in feed.StopTimes)
        {
            if (!feed.TripsById.ContainsKey(st.TripId))
                errors.Add($"stop_times.txt: unknown trip_id '{st.TripId}'");
            if (!feed.StopsById.ContainsKey(st.StopId))
                errors.Add($"stop_times.txt: unknown stop_id '{st.StopId}'");
        }
        // Deduplicate repeated reference errors from large feeds.
        var deduped = errors.Distinct().ToList();
        errors.Clear();
        errors.AddRange(deduped);

        var tripsWithTimes = feed.StopTimes.Select(st => st.TripId).ToHashSet(StringComparer.Ordinal);
        foreach (var trip in feed.Trips)
            if (!tripsWithTimes.Contains(trip.Id))
                warnings.Add($"trips.txt: trip '{trip.Id}' has no stop_times");
        var servedStops = feed.StopTimes.Select(st => st.StopId).ToHashSet(StringComparer.Ordinal);
        var unserved = feed.Stops.Count(s => !servedStops.Contains(s.Id));
        if (unserved > 0) warnings.Add($"stops.txt: {unserved} stop(s) are never served by any trip");
    }

    private static double? ParseDouble(string text, string file, int line, string column, List<string> errors)
    {
        if (text.Length == 0) return null;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return value;
        errors.Add($"{file}:{line}: {column} '{text}' is not a number");
        return null;
    }

    private static bool TryParseDate(string text, out DateOnly date) =>
        DateOnly.TryParseExact(text.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out date);
}
