using System.IO.Compression;
using TransitForge.Core;

namespace TransitForge.Tests;

public class LoaderTests
{
    [Fact]
    public void CsvHandlesQuotedCommasQuotesAndCrlf()
    {
        var rows = Csv.Parse("stop_id,stop_name\r\nA,\"Alpha, \"\"Main\"\" Station\"\r\nB,Beta\r\n");
        Assert.Equal(2, rows.Count);
        Assert.Equal("Alpha, \"Main\" Station", rows[0].Get("stop_name"));
        Assert.Equal(2, rows[0].Line);
    }

    [Fact]
    public void CsvColumnOrderDoesNotMatter()
    {
        var result = TestFeed.Load(stops: """
            stop_name,stop_lon,stop_id,stop_lat
            Alpha,74.3000,A,31.5000
            Beta,74.3000,B,31.5100
            Gamma,74.3000,C,31.5200
            """);
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal("Alpha", result.Feed.StopsById["A"].Name);
    }

    [Theory]
    [InlineData("08:00:00", 28800)]
    [InlineData("25:10:00", 90600)]
    [InlineData("8:05", 29100)]
    public void GtfsTimeParsesPastMidnight(string text, int expected) =>
        Assert.Equal(expected, GtfsTime.Parse(text));

    [Theory]
    [InlineData("08:60:00")]
    [InlineData("soon")]
    [InlineData("08")]
    public void GtfsTimeRejectsGarbage(string text) =>
        Assert.False(GtfsTime.TryParse(text, out _));

    [Fact]
    public void ClockFormatWrapsPastMidnight()
    {
        Assert.Equal("01:10", GtfsTime.FormatClock(90600));
        Assert.Equal("25:10:00", GtfsTime.FormatService(90600));
    }

    [Fact]
    public void MissingRequiredFileIsAnError()
    {
        var result = GtfsLoader.LoadFrom(_ => null);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("stops.txt"));
    }

    [Fact]
    public void DuplicateStopIdIsAnErrorWithLineNumber()
    {
        var result = TestFeed.Load(stops: """
            stop_id,stop_name,stop_lat,stop_lon
            A,Alpha,31.5000,74.3000
            A,Alpha Again,31.5100,74.3000
            """);
        Assert.Contains(result.Errors, e => e.Contains("stops.txt:3") && e.Contains("duplicate"));
    }

    [Fact]
    public void UnknownRouteReferenceIsAnError()
    {
        var result = TestFeed.Load(trips: """
            route_id,service_id,trip_id,direction_id,trip_headsign
            NOPE,DAILY,T1,0,Gamma
            """);
        Assert.Contains(result.Errors, e => e.Contains("unknown route_id 'NOPE'"));
    }

    [Fact]
    public void BackwardsStopTimesAreAnError()
    {
        var result = TestFeed.Load(stopTimes: """
            trip_id,arrival_time,departure_time,stop_id,stop_sequence
            T1,08:00:00,08:00:00,A,1
            T1,07:50:00,07:50:00,B,2
            """);
        Assert.Contains(result.Errors, e => e.Contains("backwards in time"));
    }

    [Fact]
    public void DuplicateStopSequenceIsAnError()
    {
        var result = TestFeed.Load(stopTimes: """
            trip_id,arrival_time,departure_time,stop_id,stop_sequence
            T1,08:00:00,08:00:00,A,1
            T1,08:10:00,08:10:00,B,1
            """);
        Assert.Contains(result.Errors, e => e.Contains("duplicate stop_sequence"));
    }

    [Fact]
    public void UnservedStopIsOnlyAWarning()
    {
        var result = TestFeed.Load();
        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Contains("never served"));
    }

    [Fact]
    public void CalendarExceptionRemovesService()
    {
        var feed = TestFeed.Load(calendarDates: """
            service_id,date,exception_type
            DAILY,20261216,2
            """).Feed;
        Assert.False(feed.IsServiceActive("DAILY", TestFeed.Wednesday));
        Assert.True(feed.IsServiceActive("DAILY", TestFeed.Wednesday.AddDays(1)));
    }

    [Fact]
    public void CalendarExceptionAddsServiceOnWeekend()
    {
        var saturday = new DateOnly(2026, 12, 19);
        var feed = TestFeed.Load(calendarDates: """
            service_id,date,exception_type
            WEEKDAY,20261219,1
            """).Feed;
        Assert.True(feed.IsServiceActive("WEEKDAY", saturday));
    }

    [Fact]
    public void LoadsFromZipArchive()
    {
        var path = Path.Combine(Path.GetTempPath(), $"transitforge-{Guid.NewGuid():N}.zip");
        try
        {
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                foreach (var (name, content) in SampleFeed.Files)
                {
                    var entry = archive.CreateEntry(name);
                    using var writer = new StreamWriter(entry.Open());
                    writer.Write(content);
                }
            }
            var result = GtfsLoader.Load(path);
            Assert.True(result.IsValid, string.Join("; ", result.Errors));
            Assert.Equal(8, result.Feed.Stops.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SampleFeedIsValid()
    {
        var result = SampleFeed.Load();
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void HaversineMatchesKnownDistance()
    {
        // One degree of latitude is about 111.2 km.
        var meters = Geo.HaversineMeters(31.0, 74.0, 32.0, 74.0);
        Assert.InRange(meters, 110_500, 111_900);
    }
}
