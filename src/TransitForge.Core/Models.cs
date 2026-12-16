namespace TransitForge.Core;

/// <summary>A GTFS stop (stops.txt). Coordinates are optional in the spec.</summary>
public sealed record Stop(string Id, string Name, double? Latitude, double? Longitude);

/// <summary>A GTFS route (routes.txt). Type follows the GTFS route_type table
/// (0 tram, 1 subway, 2 rail, 3 bus, 4 ferry, ...).</summary>
public sealed record RouteInfo(string Id, string ShortName, string LongName, int Type)
{
    public string DisplayName => ShortName.Length > 0 ? ShortName : LongName;
}

/// <summary>A GTFS trip (trips.txt): one run of a vehicle along a route.</summary>
public sealed record TripInfo(string Id, string RouteId, string ServiceId, int DirectionId, string Headsign);

/// <summary>One scheduled visit of a trip to a stop (stop_times.txt).
/// Times are seconds since noon minus 12h of the service day, so a 01:10
/// departure after midnight is stored as 25:10:00 = 90600. Pickup/DropOff
/// follow GTFS: 0 regular, 1 none, 2 phone agency, 3 coordinate with driver.</summary>
public sealed record StopTime(
    string TripId, string StopId, int Sequence, int Arrival, int Departure,
    int PickupType = 0, int DropOffType = 0)
{
    public bool CanBoard => PickupType != 1;
    public bool CanAlight => DropOffType != 1;
}

/// <summary>Weekly service pattern (calendar.txt). Days[0] is Monday.</summary>
public sealed record ServiceCalendar(string ServiceId, bool[] Days, DateOnly Start, DateOnly End);

/// <summary>One-date service override (calendar_dates.txt).
/// ExceptionType 1 = service added, 2 = service removed.</summary>
public sealed record ServiceException(string ServiceId, DateOnly Date, int ExceptionType);

/// <summary>A transfer rule (transfers.txt). From == To means the minimum
/// time needed to change vehicles at that stop.</summary>
public sealed record TransferRule(string FromStopId, string ToStopId, int MinSeconds);

/// <summary>Headway-based service (frequencies.txt): the template trip is
/// repeated every HeadwaySeconds between Start and End.</summary>
public sealed record Frequency(string TripId, int Start, int End, int HeadwaySeconds);

/// <summary>A parsed GTFS feed. Lists keep file order; dictionaries are
/// built by the loader for id lookups.</summary>
public sealed class Feed
{
    public List<Stop> Stops { get; } = new();
    public List<RouteInfo> Routes { get; } = new();
    public List<TripInfo> Trips { get; } = new();
    public List<StopTime> StopTimes { get; } = new();
    public List<ServiceCalendar> Calendars { get; } = new();
    public List<ServiceException> Exceptions { get; } = new();
    public List<TransferRule> Transfers { get; } = new();
    public List<Frequency> Frequencies { get; } = new();

    public Dictionary<string, Stop> StopsById { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, RouteInfo> RoutesById { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, TripInfo> TripsById { get; } = new(StringComparer.Ordinal);

    /// <summary>True when the service runs on the given date: the weekly
    /// calendar decides, calendar_dates exceptions override it.</summary>
    public bool IsServiceActive(string serviceId, DateOnly date)
    {
        var active = false;
        foreach (var cal in Calendars)
        {
            if (cal.ServiceId != serviceId) continue;
            var mondayIndex = ((int)date.DayOfWeek + 6) % 7;
            active = date >= cal.Start && date <= cal.End && cal.Days[mondayIndex];
            break;
        }
        foreach (var ex in Exceptions)
        {
            if (ex.ServiceId == serviceId && ex.Date == date)
                active = ex.ExceptionType == 1;
        }
        return active;
    }

    public IEnumerable<Stop> SearchStops(string query) =>
        Stops.Where(s =>
            s.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            s.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Result of loading a feed: the feed plus every problem found.
/// Errors make the feed unusable for planning; warnings do not.</summary>
public sealed record LoadResult(Feed Feed, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
{
    public bool IsValid => Errors.Count == 0;
}

public sealed class GtfsException(string message) : Exception(message);
