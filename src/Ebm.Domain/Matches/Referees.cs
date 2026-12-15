using System.Globalization;
using Ebm.Domain.Scouting;

namespace Ebm.Domain.Matches;

/// <summary>
/// A referee and his tendencies (docs/MATCH_ENGINE.md §14). <see cref="Strictness"/> −1 (lets them play) … +1
/// (whistle-happy); <see cref="HomeBias"/> 0 … 1 (favours the home side); <see cref="Temper"/> 0 … 1 (quick with
/// technical fouls).
/// </summary>
public sealed record Referee(string Name, string Country, double Strictness, double HomeBias, double Temper);

/// <summary>The three referees of a game and what their tendencies do to it.</summary>
public sealed record RefereeCrew(IReadOnlyList<Referee> Referees)
{
    public static RefereeCrew Neutral { get; } = new([]);

    public double Strictness => Referees.Count == 0 ? 0 : Referees.Average(r => r.Strictness);

    public double HomeBias => Referees.Count == 0 ? 0 : Referees.Average(r => r.HomeBias);

    public double Temper => Referees.Count == 0 ? 0.3 : Referees.Average(r => r.Temper);

    /// <summary>Every foul chance is multiplied by this: 0.82 (lets them play) to 1.18 (whistle-happy).</summary>
    public double FoulFactor => 1 + (0.18 * Strictness);

    /// <summary>Extra foul factor for the visitors (and a little less for the home side): up to +10% / −5%.</summary>
    public double AwayFoulFactor => 1 + (0.1 * HomeBias);

    public double HomeFoulFactor => 1 - (0.05 * HomeBias);

    /// <summary>Technical foul chances are multiplied by this: 0.5 (patient) to 2 (short fuse).</summary>
    public double TechnicalFactor => 0.5 + (1.5 * Temper);

    /// <summary>A short read of the crew for the pre-game card.</summary>
    public string Tendency
    {
        get
        {
            if (Referees.Count == 0)
            {
                return string.Empty;
            }

            List<string> notes = [];
            notes.Add(Strictness >= 0.3 ? "whistle-happy" : Strictness <= -0.3 ? "let them play" : "average whistle");
            if (Temper >= 0.6)
            {
                notes.Add("quick with technicals");
            }

            if (HomeBias >= 0.55)
            {
                notes.Add("known to favour the home side");
            }

            var fouls = string.Create(CultureInfo.CurrentCulture, $"{(FoulFactor - 1):+0%;-0%;±0%} fouls");
            return $"{string.Join(", ", notes)} ({fouls})";
        }
    }

    public string Names => string.Join(", ", Referees.Select(r => $"{r.Name} ({r.Country})"));
}

/// <summary>
/// The referee pools and crew assignments. Deterministic and stored nowhere: a country always has the same referees
/// with the same tendencies, and a fixture always gets the same crew.
/// </summary>
public static class Referees
{
    public const int PoolSize = 12;

    public const int CrewSize = 3;

    private static readonly string[] Initials = ["A.", "B.", "C.", "D.", "E.", "F.", "G.", "I.", "J.", "K.", "L.", "M.", "N.", "O.", "P.", "R.", "S.", "T.", "V.", "Z."];

    private static readonly string[] Surnames =
    [
        "Lottermoser", "Belošević", "Rocha", "Javor", "Vázquez", "Mazzoni", "Kardum", "Radojković", "Peruga", "Ryzhyk",
        "Anastopoulos", "Boltauzer", "Hordov", "Christodoulou", "Pukl", "Sahin", "Martín", "Lamonica", "Jovčić", "Kozlowski",
        "Garcia", "Paternicò", "Bissang", "Lazare", "Ozer", "Vojinović", "Kalliris", "Rutešić", "Vulić", "Bittner",
        "Ruzzier", "Kozlovskis", "Szabó", "Nedović", "Herreros", "Begnis", "Shemmesh", "Calbucci", "Kraljević", "Pastusiak",
        "Mavrides", "Rosso", "Aliaga", "Sukys", "Gonzalez", "Stojanov", "Ciaglia", "Dragojević", "Laurent", "Navarro",
    ];

    /// <summary>The referees of a country, from a stable seed of its ID.</summary>
    public static IReadOnlyList<Referee> Pool(Guid countrySeed, string country)
    {
        var random = new Random(ScoutingRules.StableSeed(countrySeed, Guid.Empty, 7919));
        var names = Surnames.OrderBy(_ => random.Next()).Take(PoolSize).ToList();
        return
        [
            .. names.Select(surname =>
            {
                var r = new Random(ScoutingRules.StableSeed(countrySeed, Guid.Empty, surname.GetStableHash()));
                return new Referee(
                    $"{Initials[r.Next(Initials.Length)]} {surname}",
                    country,
                    Math.Round((r.NextDouble() * 2) - 1, 2),
                    Math.Round(r.NextDouble(), 2),
                    Math.Round(r.NextDouble(), 2));
            }),
        ];
    }

    /// <summary>The crew of a fixture: three referees of the pool, picked from a stable seed of the fixture.</summary>
    public static RefereeCrew Crew(FixtureId fixtureId, IReadOnlyList<Referee> pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        if (pool.Count == 0)
        {
            return RefereeCrew.Neutral;
        }

        var random = new Random(ScoutingRules.StableSeed(fixtureId.Value, Guid.Empty, 104729));
        return new RefereeCrew([.. pool.OrderBy(r => r.Name, StringComparer.Ordinal).OrderBy(_ => random.Next()).Take(CrewSize)]);
    }

    /// <summary>A string hash that is the same on every run (string.GetHashCode is not).</summary>
    private static int GetStableHash(this string text)
    {
        unchecked
        {
            var hash = 23;
            foreach (var ch in text)
            {
                hash = (hash * 31) + ch;
            }

            return hash;
        }
    }
}
