using TransitForge.Core;

namespace TransitForge.Tests;

/// <summary>Builds small in-memory GTFS feeds for tests. Defaults: stops
/// A..E on a line ~1.1 km apart (too far to walk between), one daily
/// service, so each test only declares what it varies.</summary>
public static class TestFeed
{
    public static readonly DateOnly Wednesday = new(2026, 12, 16);

    public static LoadResult Load(
        string stops = """
            stop_id,stop_name,stop_lat,stop_lon
            A,Alpha,31.5000,74.3000
            B,Beta,31.5100,74.3000
            C,Gamma,31.5200,74.3000
            D,Delta,31.5300,74.3000
            E,Epsilon,31.5400,74.3000
            """,
        string routes = """
            route_id,route_short_name,route_long_name,route_type
            R1,R1,Route One,3
            R2,R2,Route Two,3
            """,
        string calendar = """
            service_id,monday,tuesday,wednesday,thursday,friday,saturday,sunday,start_date,end_date
            DAILY,1,1,1,1,1,1,1,20260101,20261231
            WEEKDAY,1,1,1,1,1,0,0,20260101,20261231
            """,
        string trips = """
            route_id,service_id,trip_id,direction_id,trip_headsign
            R1,DAILY,T1,0,Gamma
            """,
        string stopTimes = """
            trip_id,arrival_time,departure_time,stop_id,stop_sequence
            T1,08:00:00,08:00:00,A,1
            T1,08:10:00,08:10:00,B,2
            T1,08:20:00,08:20:00,C,3
            """,
        string? calendarDates = null,
        string? transfers = null,
        string? frequencies = null)
    {
        var files = new Dictionary<string, string?>
        {
            ["stops.txt"] = stops,
            ["routes.txt"] = routes,
            ["calendar.txt"] = calendar,
            ["trips.txt"] = trips,
            ["stop_times.txt"] = stopTimes,
            ["calendar_dates.txt"] = calendarDates,
            ["transfers.txt"] = transfers,
            ["frequencies.txt"] = frequencies,
        };
        return GtfsLoader.LoadFrom(name => files.GetValueOrDefault(name));
    }

    public static Timetable Timetable(LoadResult result, DateOnly? date = null)
    {
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        return Core.Timetable.Build(result.Feed, date ?? Wednesday);
    }

    public static Journey? Plan(
        LoadResult result, string from, string to, string at,
        PlanOptions? options = null, DateOnly? date = null) =>
        Planner.Plan(Timetable(result, date), from, to, GtfsTime.Parse(at), options);
}
