namespace TransitForge.Core;

/// <summary>
/// A small built-in demo network ("Demo City") so `transitforge demo`
/// works with no download. It is deliberately shaped to show why routing
/// is interesting: the direct Crosstown bus is slow, and the fastest
/// Airport trip rides the Metro one stop, walks 250 m to the Express
/// stop, and beats the direct bus by over half an hour.
/// The same network ships as GTFS text files under samples/demo-feed/.
/// </summary>
public static class SampleFeed
{
    public static LoadResult Load() => GtfsLoader.LoadFrom(name => Files.GetValueOrDefault(name));

    public static readonly IReadOnlyDictionary<string, string> Files = new Dictionary<string, string>
    {
        ["stops.txt"] = """
            stop_id,stop_name,stop_lat,stop_lon
            UNI,University,31.5200,74.3500
            LIB,Library,31.5250,74.3550
            MKT,Old Market,31.5300,74.3600
            CEN,Central Station,31.5350,74.3650
            CENX,Central Express Stop,31.5372,74.3650
            HSP,Hospital,31.5450,74.3700
            TEC,Tech Park,31.5550,74.3800
            AIR,Airport,31.5750,74.4000
            """,
        ["routes.txt"] = """
            route_id,route_short_name,route_long_name,route_type
            M1,M1,Metro Line 1,1
            X9,X9,Airport Express,3
            C4,C4,Crosstown Local,3
            """,
        ["calendar.txt"] = """
            service_id,monday,tuesday,wednesday,thursday,friday,saturday,sunday,start_date,end_date
            DAILY,1,1,1,1,1,1,1,20260101,20261231
            WEEKDAY,1,1,1,1,1,0,0,20260101,20261231
            """,
        ["calendar_dates.txt"] = """
            service_id,date,exception_type
            WEEKDAY,20261225,2
            """,
        ["trips.txt"] = """
            route_id,service_id,trip_id,direction_id,trip_headsign
            M1,DAILY,M1-0800,0,Central Station
            M1,DAILY,M1-0815,0,Central Station
            M1,DAILY,M1-0830,0,Central Station
            X9,DAILY,X9-0812,0,Airport
            X9,DAILY,X9-0842,0,Airport
            C4,WEEKDAY,C4-0805,0,Airport
            """,
        ["stop_times.txt"] = """
            trip_id,arrival_time,departure_time,stop_id,stop_sequence
            M1-0800,08:00:00,08:00:00,UNI,1
            M1-0800,08:04:00,08:04:30,LIB,2
            M1-0800,08:08:00,08:08:30,MKT,3
            M1-0800,08:12:00,08:12:00,CEN,4
            M1-0815,08:15:00,08:15:00,UNI,1
            M1-0815,08:19:00,08:19:30,LIB,2
            M1-0815,08:23:00,08:23:30,MKT,3
            M1-0815,08:27:00,08:27:00,CEN,4
            M1-0830,08:30:00,08:30:00,UNI,1
            M1-0830,08:34:00,08:34:30,LIB,2
            M1-0830,08:38:00,08:38:30,MKT,3
            M1-0830,08:42:00,08:42:00,CEN,4
            X9-0812,08:17:00,08:17:00,CENX,1
            X9-0812,08:25:00,08:25:30,HSP,2
            X9-0812,08:33:00,08:33:30,TEC,3
            X9-0812,08:45:00,08:45:00,AIR,4
            X9-0842,08:47:00,08:47:00,CENX,1
            X9-0842,08:55:00,08:55:30,HSP,2
            X9-0842,09:03:00,09:03:30,TEC,3
            X9-0842,09:15:00,09:15:00,AIR,4
            C4-0805,08:05:00,08:05:00,UNI,1
            C4-0805,08:20:00,08:20:00,MKT,2
            C4-0805,08:40:00,08:40:00,CEN,3
            C4-0805,09:00:00,09:00:00,HSP,4
            C4-0805,09:25:00,09:25:00,AIR,5
            """,
        ["transfers.txt"] = """
            from_stop_id,to_stop_id,transfer_type,min_transfer_time
            CEN,CEN,2,180
            """,
    };
}
