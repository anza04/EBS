using System.Globalization;
using Ebm.Domain.Common;
using Ebm.Services.Careers;

namespace Ebm.DataImport.Sources;

/// <summary>
/// Reads a standings CSV file (docs/SEASON_LIFECYCLE.md §8): a header with the columns <c>date</c>, <c>competition</c>,
/// <c>club</c>, <c>won</c>, <c>lost</c>, <c>pointsFor</c>, <c>pointsAgainst</c> (any order, case ignored), then one row
/// per club. Every row carries the same date (yyyy-MM-dd, or dd/MM/yyyy as a spreadsheet may save it). Fields are
/// separated by commas, or by semicolons when the header has no comma (a spreadsheet in a comma-decimal locale).
/// </summary>
internal sealed class StandingsFileReader : IStandingsFileReader
{
    private static readonly string[] DateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy"];

    private static readonly string[] Columns = ["date", "competition", "club", "won", "lost", "pointsFor", "pointsAgainst"];

    public StartingStandings Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DomainValidationException($"The standings file cannot be read: {e.Message}");
        }

        return Parse(text);
    }

    internal static StartingStandings Parse(string text)
    {
        IReadOnlyList<CsvParser.Row> rows;
        try
        {
            text = text.TrimStart('\uFEFF');
            var firstLine = text.AsSpan(0, text.IndexOf('\n') is var end and >= 0 ? end : text.Length);
            rows = CsvParser.Parse(text, firstLine.Contains(',') || !firstLine.Contains(';') ? ',' : ';');
        }
        catch (FormatException e)
        {
            throw new DomainValidationException($"The standings file is not valid CSV: {e.Message}");
        }

        if (rows.Count < 2)
        {
            throw new DomainValidationException("The standings file needs a header and at least one club.");
        }

        var header = rows[0].Fields.Select(f => f.Trim()).ToList();
        var index = Columns.ToDictionary(c => c, c => header.FindIndex(h => string.Equals(h, c, StringComparison.OrdinalIgnoreCase)));
        if (index.Where(i => i.Value < 0).Select(i => i.Key).ToList() is { Count: > 0 } missing)
        {
            throw new DomainValidationException($"The standings file has no column {string.Join(", ", missing)}.");
        }

        DateOnly? date = null;
        var standings = new List<StartingStanding>();
        foreach (var row in rows.Skip(1))
        {
            string Field(string column) => index[column] < row.Fields.Count ? row.Fields[index[column]].Trim() : string.Empty;
            int Number(string column) => int.TryParse(Field(column), NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                ? n
                : throw new DomainValidationException($"Line {row.Line}: {column} must be a whole number, not '{Field(column)}'.");

            if (!DateOnly.TryParseExact(Field("date"), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var rowDate))
            {
                throw new DomainValidationException($"Line {row.Line}: the date must be yyyy-MM-dd, not '{Field("date")}'.");
            }

            if ((date ??= rowDate) != rowDate)
            {
                throw new DomainValidationException($"Line {row.Line}: every row must have the same date ({date:yyyy-MM-dd}).");
            }

            if (Field("competition").Length == 0 || Field("club").Length == 0)
            {
                throw new DomainValidationException($"Line {row.Line}: competition and club are required.");
            }

            standings.Add(new StartingStanding(Field("competition"), Field("club"), Number("won"), Number("lost"), Number("pointsFor"), Number("pointsAgainst")));
        }

        return new StartingStandings(date!.Value, standings);
    }
}
