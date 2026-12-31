using System.Text;
using System.Text.RegularExpressions;
using EmulatorPCHub.Core.Models;

namespace EmulatorPCHub.Library;

/// <summary>Ein Bild aus dem Import-Ordner, das zu einem Spiel passt.</summary>
public sealed record CoverMatch(GameEntry Game, string Image);

/// <summary>
/// Ordnet die Bilder eines Ordners den Spielen zu: nach der ID im Dateinamen (Title-ID bzw. Disc-ID), sonst nach dem Namen
/// (angezeigter, eigener oder erkannter Titel bzw. Name der Spieldatei). Nichts wird heruntergeladen.
/// </summary>
public static partial class CoverImport
{
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp"];

    public static IReadOnlyList<string> Images(string folder) =>
        Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
            .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Höchstens ein Bild je Spiel; die ID geht vor dem Namen.</summary>
    public static IReadOnlyList<CoverMatch> Match(IEnumerable<GameEntry> games, IReadOnlyList<string> images)
    {
        var byName = images.ToLookup(i => Normalize(Path.GetFileNameWithoutExtension(i)));
        var result = new List<CoverMatch>();
        foreach (var game in games)
        {
            var image = images.FirstOrDefault(i => HasId(Path.GetFileNameWithoutExtension(i), game.GameCode))
                        ?? Names(game).Select(Normalize).Where(n => n.Length > 0).SelectMany(n => byName[n]).FirstOrDefault();
            if (image != null)
                result.Add(new CoverMatch(game, image));
        }
        return result;
    }

    // Lange Title-IDs sind eindeutig; kurze Disc-IDs zählen nur als ganzer Name oder in Klammern (sonst träfe „AXVD“ mitten im Wort)
    private static bool HasId(string name, string? code) =>
        !string.IsNullOrEmpty(code) &&
        (name.Equals(code, StringComparison.OrdinalIgnoreCase)
         || name.Contains($"[{code}]", StringComparison.OrdinalIgnoreCase)
         || code.Length == 16 && name.Contains(code, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> Names(GameEntry g) =>
        new[] { g.DisplayTitle, g.Title }.Concat(g.Languages.Titles.Values).Concat(g.Languages.DetectedTitles.Values)
            .Append(Path.GetFileNameWithoutExtension(g.Path));

    [GeneratedRegex(@"[\[\(\{][^\]\)\}]*[\]\)\}]")]
    private static partial Regex Brackets();

    /// <summary>Vergleichsform: ohne Klammerzusätze, Akzente, Leer- und Satzzeichen („Pokémon Y“ = „pokemony“).</summary>
    private static string Normalize(string name) =>
        new(Brackets().Replace(name, " ").Normalize(NormalizationForm.FormD)
            .Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
