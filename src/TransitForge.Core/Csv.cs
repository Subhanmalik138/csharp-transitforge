namespace TransitForge.Core;

/// <summary>One CSV record with the 1-based line it started on, so loader
/// errors can point at the exact row of the feed file.</summary>
public sealed record CsvRow(int Line, IReadOnlyDictionary<string, string> Fields)
{
    public string Get(string column) =>
        Fields.TryGetValue(column, out var value) ? value.Trim() : "";
    public bool Has(string column) => Get(column).Length > 0;
}

/// <summary>
/// Minimal RFC 4180 CSV reader for GTFS text files: quoted fields, embedded
/// commas/quotes/newlines, CRLF or LF endings, optional UTF-8 BOM. GTFS
/// files are header-first; column order varies between agencies, so rows
/// are exposed by column name.
/// </summary>
public static class Csv
{
    public static List<CsvRow> Parse(string text)
    {
        var records = SplitRecords(text);
        var rows = new List<CsvRow>();
        if (records.Count == 0) return rows;

        var header = records[0].Fields.Select(h => h.Trim().TrimStart('﻿')).ToList();
        for (var i = 1; i < records.Count; i++)
        {
            var (line, fields) = records[i];
            if (fields.All(f => f.Trim().Length == 0)) continue; // blank line
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < header.Count; c++)
                map[header[c]] = c < fields.Count ? fields[c] : "";
            rows.Add(new CsvRow(line, map));
        }
        return rows;
    }

    private static List<(int Line, List<string> Fields)> SplitRecords(string text)
    {
        var records = new List<(int, List<string>)>();
        var fields = new List<string>();
        var field = new System.Text.StringBuilder();
        var inQuotes = false;
        var line = 1;
        var recordLine = 1;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else
                {
                    if (ch == '\n') line++;
                    field.Append(ch);
                }
                continue;
            }
            switch (ch)
            {
                case '"':
                    inQuotes = true;
                    break;
                case ',':
                    fields.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    fields.Add(field.ToString());
                    field.Clear();
                    records.Add((recordLine, fields));
                    fields = new List<string>();
                    line++;
                    recordLine = line;
                    break;
                default:
                    field.Append(ch);
                    break;
            }
        }
        if (field.Length > 0 || fields.Count > 0)
        {
            fields.Add(field.ToString());
            records.Add((recordLine, fields));
        }
        return records;
    }
}

/// <summary>
/// GTFS times are HH:MM:SS measured from "noon minus 12 hours" of the
/// service day, so hours run past 24 for after-midnight service
/// (25:10:00 is 01:10 on the next clock day). Everything inside
/// TransitForge is seconds in that same frame.
/// </summary>
public static class GtfsTime
{
    public static bool TryParse(string text, out int seconds)
    {
        seconds = 0;
        var parts = text.Trim().Split(':');
        if (parts.Length is < 2 or > 3) return false;
        if (!int.TryParse(parts[0], out var h) || h < 0 || h > 48) return false;
        if (!int.TryParse(parts[1], out var m) || m < 0 || m > 59) return false;
        var s = 0;
        if (parts.Length == 3 && (!int.TryParse(parts[2], out s) || s < 0 || s > 59)) return false;
        seconds = h * 3600 + m * 60 + s;
        return true;
    }

    public static int Parse(string text) =>
        TryParse(text, out var seconds)
            ? seconds
            : throw new FormatException($"Invalid GTFS time '{text}' (expected HH:MM:SS)");

    /// <summary>Clock-face format: 90600 -> "01:10".</summary>
    public static string FormatClock(int seconds)
    {
        var wrapped = ((seconds % 86400) + 86400) % 86400;
        return $"{wrapped / 3600:D2}:{wrapped % 3600 / 60:D2}";
    }

    /// <summary>Service-day format keeping hours past 24: 90600 -> "25:10:00".</summary>
    public static string FormatService(int seconds) =>
        $"{seconds / 3600:D2}:{seconds % 3600 / 60:D2}:{seconds % 60:D2}";

    public static string FormatDuration(int seconds)
    {
        if (seconds < 60) return $"{seconds}s";
        var minutes = seconds / 60;
        if (minutes < 60) return seconds % 60 == 0 ? $"{minutes} min" : $"{minutes}m {seconds % 60}s";
        return $"{minutes / 60}h {minutes % 60:D2}m";
    }
}
