using System.IO;

namespace Ebm.Desktop.Startup;

/// <summary>The datasets and templates shipped next to the executable (<c>data</c>, see Ebm.Desktop.csproj).</summary>
public static class GameData
{
    public static string Folder => Path.Combine(AppContext.BaseDirectory, "data");

    /// <summary>The files of the real leagues dataset (docs/PLAYER_DATABASE.md §7), imported together; empty when not shipped.</summary>
    public static IReadOnlyList<string> RealLeaguesFiles()
    {
        var folder = Path.Combine(Folder, "real-leagues");
        return Directory.Exists(folder)
            ? [.. Directory.EnumerateFiles(folder).Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase)]
            : [];
    }

    /// <summary>The standings templates a career can start from (<c>data/templates/standings*.csv</c>, docs/SEASON_LIFECYCLE.md §8).</summary>
    public static IReadOnlyList<string> StandingsTemplates()
    {
        var folder = Path.Combine(Folder, "templates");
        return Directory.Exists(folder) ? [.. Directory.EnumerateFiles(folder, "standings*.csv").Order(StringComparer.OrdinalIgnoreCase)] : [];
    }
}
