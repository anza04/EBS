using System.Reflection;
using Ebm.DataImport.Sources;
using Ebm.Domain.Common;

namespace Ebm.Tests.Unit.DataImport;

public sealed class StandingsFileReaderTests
{
    [Fact]
    public void Reads_the_date_and_one_record_per_club_in_any_column_order()
    {
        var standings = StandingsFileReader.Parse(
            "Club,Competition,Date,Won,Lost,PointsFor,PointsAgainst\n\"Aurora Milano\",Serie A,2027-01-10,6,0,520,450\nLeoni Roma,SA,2027-01-10,0,6,450,520\n");

        Assert.Equal(new DateOnly(2027, 1, 10), standings.Date);
        Assert.Equal(2, standings.Rows.Count);
        Assert.Equal(("Aurora Milano", "Serie A", 6, 0, 520, 450), standings.Rows[0] is var r ? (r.Club, r.Competition, r.Won, r.Lost, r.PointsFor, r.PointsAgainst) : default);
    }

    [Theory]
    [InlineData("date,competition,club,won,lost,pointsFor\n2027-01-10,SA,X,1,0,80\n")]
    [InlineData("date,competition,club,won,lost,pointsFor,pointsAgainst\n2027-01-10,SA,X,1,0,80,70\n2027-01-11,SA,Y,0,1,70,80\n")]
    [InlineData("date,competition,club,won,lost,pointsFor,pointsAgainst\n2027-13-10,SA,X,1,0,80,70\n")]
    [InlineData("date,competition,club,won,lost,pointsFor,pointsAgainst\n2027-01-10,SA,X,one,0,80,70\n")]
    [InlineData("date,competition,club,won,lost,pointsFor,pointsAgainst\n")]
    public void Refuses_a_bad_file(string text) =>
        Assert.Throws<DomainValidationException>(() => StandingsFileReader.Parse(text));

    [Fact]
    public void Reads_a_semicolon_file_with_day_month_year_dates_as_a_spreadsheet_saves_it()
    {
        var standings = StandingsFileReader.Parse("\uFEFFdate;competition;club;won;lost;pointsFor;pointsAgainst\r\n10/01/2027;LBA;Olimpia Milano;6;0;540;480\r\n");

        Assert.Equal(new DateOnly(2027, 1, 10), standings.Date);
        Assert.Equal(("LBA", "Olimpia Milano", 6), standings.Rows[0] is var r ? (r.Competition, r.Club, r.Won) : default);
    }

    [Fact]
    public void The_template_lists_every_club_of_the_real_leagues()
    {
        var data = typeof(StandingsFileReaderTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "RepositoryDataPath").Value!;
        var standings = new StandingsFileReader().Read(Path.Combine(data, "templates", "standings.csv"));

        Assert.Equal(138, standings.Rows.Count);
        Assert.Equal(8, standings.Rows.Select(r => r.Competition).Distinct().Count());
    }
}
