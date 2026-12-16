using TransitForge.Core;

namespace TransitForge.Tests;

public class PlannerTests
{
    [Fact]
    public void DirectRideNeedsNoTransfer()
    {
        var journey = TestFeed.Plan(TestFeed.Load(), "A", "C", "07:55:00");
        Assert.NotNull(journey);
        Assert.Equal(GtfsTime.Parse("08:20:00"), journey!.Arrival);
        Assert.Equal(0, journey.Transfers);
        Assert.Equal(2, journey.Legs[0].StopsRidden);
    }

    [Fact]
    public void MissedDepartureMeansNoJourney()
    {
        Assert.Null(TestFeed.Plan(TestFeed.Load(), "A", "C", "08:01:00"));
    }

    [Fact]
    public void SameOriginAndDestinationIsEmptyJourney()
    {
        var journey = TestFeed.Plan(TestFeed.Load(), "A", "A", "08:00:00");
        Assert.NotNull(journey);
        Assert.Empty(journey!.Legs);
    }

    [Fact]
    public void TransferBeatsSlowDirectBus()
    {
        var result = TestFeed.Load(
            trips: """
                route_id,service_id,trip_id,direction_id,trip_headsign
                R1,DAILY,FAST1,0,Gamma
                R2,DAILY,FAST2,0,Epsilon
                R1,DAILY,SLOW,0,Epsilon
                """,
            stopTimes: """
                trip_id,arrival_time,departure_time,stop_id,stop_sequence
                FAST1,08:00:00,08:00:00,A,1
                FAST1,08:10:00,08:10:00,C,2
                FAST2,08:15:00,08:15:00,C,1
                FAST2,08:25:00,08:25:00,E,2
                SLOW,08:02:00,08:02:00,A,1
                SLOW,09:30:00,09:30:00,E,2
                """);
        var journey = TestFeed.Plan(result, "A", "E", "07:55:00");
        Assert.NotNull(journey);
        Assert.Equal(GtfsTime.Parse("08:25:00"), journey!.Arrival);
        Assert.Equal(1, journey.Transfers);
    }

    [Fact]
    public void MaxTransfersZeroForbidsChanging()
    {
        var result = TestFeed.Load(
            trips: """
                route_id,service_id,trip_id,direction_id,trip_headsign
                R1,DAILY,T1,0,Gamma
                R2,DAILY,T2,0,Epsilon
                """,
            stopTimes: """
                trip_id,arrival_time,departure_time,stop_id,stop_sequence
                T1,08:00:00,08:00:00,A,1
                T1,08:10:00,08:10:00,C,2
                T2,08:15:00,08:15:00,C,1
                T2,08:25:00,08:25:00,E,2
                """);
        Assert.Null(TestFeed.Plan(result, "A", "E", "07:55:00",
            new PlanOptions(MaxTransfers: 0)));
        Assert.NotNull(TestFeed.Plan(result, "A", "E", "07:55:00",
            new PlanOptions(MaxTransfers: 1)));
    }

    [Fact]
    public void MinimumChangeTimeCanMissAConnection()
    {
        // Arrive C 08:10, onward bus 08:11: inside the default 2-minute
        // minimum change, so the planner must take the 08:30 instead.
        var result = TestFeed.Load(
            trips: """
                route_id,service_id,trip_id,direction_id,trip_headsign
                R1,DAILY,T1,0,Gamma
                R2,DAILY,TIGHT,0,Epsilon
                R2,DAILY,LATER,0,Epsilon
                """,
            stopTimes: """
                trip_id,arrival_time,departure_time,stop_id,stop_sequence
                T1,08:00:00,08:00:00,A,1
                T1,08:10:00,08:10:00,C,2
                TIGHT,08:11:00,08:11:00,C,1
                TIGHT,08:20:00,08:20:00,E,2
                LATER,08:30:00,08:30:00,C,1
                LATER,08:40:00,08:40:00,E,2
                """);
        var journey = TestFeed.Plan(result, "A", "E", "07:55:00");
        Assert.Equal(GtfsTime.Parse("08:40:00"), journey!.Arrival);
    }

    [Fact]
    public void TransfersFileOverridesMinimumChangeTime()
    {
        var result = TestFeed.Load(
            trips: """
                route_id,service_id,trip_id,direction_id,trip_headsign
                R1,DAILY,T1,0,Gamma
                R2,DAILY,TIGHT,0,Epsilon
                """,
            stopTimes: """
                trip_id,arrival_time,departure_time,stop_id,stop_sequence
                T1,08:00:00,08:00:00,A,1
                T1,08:10:00,08:10:00,C,2
                TIGHT,08:11:00,08:11:00,C,1
                TIGHT,08:20:00,08:20:00,E,2
                """,
            transfers: """
                from_stop_id,to_stop_id,transfer_type,min_transfer_time
                C,C,2,30
                """);
        var journey = TestFeed.Plan(result, "A", "E", "07:55:00");
        Assert.Equal(GtfsTime.Parse("08:20:00"), journey!.Arrival);
    }

    [Fact]
    public void WalkingTransferBetweenNearbyStops()
    {
        // B2 is ~220 m from B: ride to B, walk, ride on.
        var result = TestFeed.Load(
            stops: """
                stop_id,stop_name,stop_lat,stop_lon
                A,Alpha,31.5000,74.3000
                B,Beta,31.5100,74.3000
                B2,Beta North,31.5120,74.3000
                E,Epsilon,31.5400,74.3000
                """,
            trips: """
                route_id,service_id,trip_id,direction_id,trip_headsign
                R1,DAILY,T1,0,Beta
                R2,DAILY,T2,0,Epsilon
                """,
            stopTimes: """
                trip_id,arrival_time,departure_time,stop_id,stop_sequence
                T1,08:00:00,08:00:00,A,1
                T1,08:10:00,08:10:00,B,2
                T2,08:20:00,08:20:00,B2,1
                T2,08:35:00,08:35:00,E,2
                """);
        var journey = TestFeed.Plan(result, "A", "E", "07:55:00");
        Assert.NotNull(journey);
        Assert.Equal(GtfsTime.Parse("08:35:00"), journey!.Arrival);
        var walk = Assert.Single(journey.Legs, leg => leg.IsWalk);
        Assert.InRange(walk.WalkMeters, 180, 260);
    }

    [Fact]
    public void WalkRadiusZeroDisablesWalkingTransfers()
    {
        var result = TestFeed.Load(
            stops: """
                stop_id,stop_name,stop_lat,stop_lon
                A,Alpha,31.5000,74.3000
                B,Beta,31.5100,74.3000
                B2,Beta North,31.5120,74.3000
                E,Epsilon,31.5400,74.3000
                """,
            trips: """
                route_id,service_id,trip_id,direction_id,trip_headsign
                R1,DAILY,T1,0,Beta
                R2,DAILY,T2,0,Epsilon
                """,
            stopTimes: """
                trip_id,arrival_time,departure_time,stop_id,stop_sequence
                T1,08:00:00,08:00:00,A,1
                T1,08:10:00,08:10:00,B,2
                T2,08:20:00,08:20:00,B2,1
                T2,08:35:00,08:35:00,E,2
                """);
        Assert.Null(TestFeed.Plan(result, "A", "E", "07:55:00",
            new PlanOptions(WalkRadiusMeters: 0)));
    }

    [Fact]
    public void AfterMidnightTripFromPreviousServiceDayIsFound()
    {
        // Night bus leaves A at 25:10 on Tuesday's service day = 01:10
        // Wednesday clock time. Planning Wednesday 00:55 must find it.
        var result = TestFeed.Load(
            trips: """
                route_id,service_id,trip_id,direction_id,trip_headsign
                R1,DAILY,NIGHT,0,Gamma
                """,
            stopTimes: """
                trip_id,arrival_time,departure_time,stop_id,stop_sequence
                NIGHT,25:10:00,25:10:00,A,1
                NIGHT,25:30:00,25:30:00,C,2
                """);
        var journey = TestFeed.Plan(result, "A", "C", "00:55:00");
        Assert.NotNull(journey);
        Assert.Equal(GtfsTime.Parse("01:30:00"), journey!.Arrival);
    }

    [Fact]
    public void WeekdayServiceDoesNotRunOnSaturday()
    {
        var result = TestFeed.Load(trips: """
            route_id,service_id,trip_id,direction_id,trip_headsign
            R1,WEEKDAY,T1,0,Gamma
            """);
        var saturday = new DateOnly(2026, 12, 19);
        Assert.Null(TestFeed.Plan(result, "A", "C", "07:55:00", date: saturday));
        Assert.NotNull(TestFeed.Plan(result, "A", "C", "07:55:00"));
    }

    [Fact]
    public void PickupTypeOneMeansNoBoarding()
    {
        var result = TestFeed.Load(stopTimes: """
            trip_id,arrival_time,departure_time,stop_id,stop_sequence,pickup_type,drop_off_type
            T1,08:00:00,08:00:00,A,1,0,1
            T1,08:10:00,08:10:00,B,2,1,0
            T1,08:20:00,08:20:00,C,3,1,0
            """);
        Assert.Null(TestFeed.Plan(result, "B", "C", "07:55:00"));
        Assert.NotNull(TestFeed.Plan(result, "A", "C", "07:55:00"));
    }

    [Fact]
    public void FrequencyTripsExpandToHeadwayRuns()
    {
        // Template trip A->C every 15 min from 08:00 to 09:00.
        var result = TestFeed.Load(
            trips: """
                route_id,service_id,trip_id,direction_id,trip_headsign
                R1,DAILY,LOOP,0,Gamma
                """,
            stopTimes: """
                trip_id,arrival_time,departure_time,stop_id,stop_sequence
                LOOP,08:00:00,08:00:00,A,1
                LOOP,08:12:00,08:12:00,C,2
                """,
            frequencies: """
                trip_id,start_time,end_time,headway_secs
                LOOP,08:00:00,09:00:00,900
                """);
        var timetable = TestFeed.Timetable(result);
        // 4 runs today (08:00/08:15/08:30/08:45) + 4 shifted from yesterday.
        Assert.Equal(8, timetable.TripCount);
        var journey = Planner.Plan(timetable, "A", "C", GtfsTime.Parse("08:20:00"));
        Assert.Equal(GtfsTime.Parse("08:42:00"), journey!.Arrival);
    }

    [Fact]
    public void DemoJourneyUsesWalkTransferAndBeatsDirectBus()
    {
        var result = SampleFeed.Load();
        var timetable = Timetable.Build(result.Feed, TestFeed.Wednesday);
        var journey = Planner.Plan(timetable, "UNI", "AIR", GtfsTime.Parse("07:55:00"));
        Assert.NotNull(journey);
        Assert.Equal(GtfsTime.Parse("08:45:00"), journey!.Arrival);
        Assert.Equal(1, journey.Transfers);
        Assert.Contains(journey.Legs, leg => leg.IsWalk);
    }

    [Fact]
    public void UnknownStopThrows()
    {
        var timetable = TestFeed.Timetable(TestFeed.Load());
        Assert.Throws<GtfsException>(() =>
            Planner.Plan(timetable, "ZZZ", "C", GtfsTime.Parse("08:00:00")));
    }

    [Fact]
    public void DeparturesBoardIsSortedAndWindowed()
    {
        var timetable = Timetable.Build(SampleFeed.Load().Feed, TestFeed.Wednesday);
        var departures = timetable.DeparturesFrom("UNI", GtfsTime.Parse("07:55:00"), 1800, 10);
        Assert.Equal(
            new[] { "08:00:00", "08:05:00", "08:15:00" },
            departures.Select(d => GtfsTime.FormatService(d.Time)).ToArray());
    }

    [Fact]
    public void LaterDepartureOnSamePatternIsCaughtAfterWalk()
    {
        // Walk from A to nearby A2 takes ~3 min; the 08:02 bus is missed,
        // the 08:20 must be used instead of giving up on the pattern.
        var result = TestFeed.Load(
            stops: """
                stop_id,stop_name,stop_lat,stop_lon
                A,Alpha,31.5000,74.3000
                A2,Alpha East,31.5020,74.3000
                C,Gamma,31.5200,74.3000
                """,
            trips: """
                route_id,service_id,trip_id,direction_id,trip_headsign
                R1,DAILY,EARLY,0,Gamma
                R1,DAILY,LATE,0,Gamma
                """,
            stopTimes: """
                trip_id,arrival_time,departure_time,stop_id,stop_sequence
                EARLY,08:02:00,08:02:00,A2,1
                EARLY,08:15:00,08:15:00,C,2
                LATE,08:20:00,08:20:00,A2,1
                LATE,08:33:00,08:33:00,C,2
                """);
        var journey = TestFeed.Plan(result, "A", "C", "08:00:00");
        Assert.Equal(GtfsTime.Parse("08:33:00"), journey!.Arrival);
    }
}
