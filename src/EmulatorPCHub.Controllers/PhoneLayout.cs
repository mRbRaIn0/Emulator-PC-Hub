using System.Text.Json;

namespace EmulatorPCHub.Controllers;

/// <summary>Ein Bedienelement auf dem Handy, in Einheiten eines 216 × 100 großen Bildschirms (quer).</summary>
public sealed record PhoneWidget(string Kind, int Code, double X, double Y, double Width, double Height);

/// <summary>
/// Touch-Anordnung für „Handy als Controller“: Das Handy liegt quer in den Händen, die Daumen erreichen links Stick und
/// Steuerkreuz, rechts A/B/X/Y und den zweiten Stick; Schultertasten und Trigger sitzen in den oberen Ecken.
/// Wird als eigenes Layout im Web Controller von PadForge gespeichert; die Seite hält jede Gruppe an ihrem Bildschirmrand.
/// </summary>
public static class PhoneLayout
{
    /// <summary>Kennung in PadForge (nur Buchstaben und Ziffern erlaubt).</summary>
    public const string Id = "epchubtouch";
    public const string Name = "Hub Touch";
    public const string Page = "custom.html?id=" + Id;

    public const double BoardWidth = 216, BoardHeight = 100;

    // Tasten-Codes von PadForge: 0 A, 1 B, 2 X, 3 Y, 4 LB, 5 RB, 6 Back, 7 Start, 10 Guide.
    // Sticks: 0 links, 3 rechts. Trigger-Regler: 2 LT, 5 RT.
    public static IReadOnlyList<PhoneWidget> Widgets { get; } =
    [
        new("slider", 2, 2, 2, 24, 30),
        new("button", 4, 30, 6, 36, 18),
        new("stick", 0, 4, 48, 46, 46),
        new("dpad", 0, 56, 60, 34, 34),

        new("button", 6, 86, 8, 13, 13),
        new("button", 10, 101.5, 6, 13, 13),
        new("button", 7, 117, 8, 13, 13),

        new("stick", 3, 120, 64, 32, 32),
        new("button", 3, 176, 37.5, 19, 19),
        new("button", 2, 157, 56.5, 19, 19),
        new("button", 1, 195, 56.5, 19, 19),
        new("button", 0, 176, 75.5, 19, 19),
        new("button", 5, 150, 6, 36, 18),
        new("slider", 5, 190, 2, 24, 30),
    ];

    /// <summary>So erwartet PadForge ein Layout: Lage und Größe als Anteile der Breite bzw. Höhe.</summary>
    public static string ToJson() => JsonSerializer.Serialize(new
    {
        id = Id,
        name = Name,
        aspect = BoardWidth / BoardHeight,
        widgets = Widgets.Select(w => new
        {
            kind = w.Kind,
            x = Math.Round(w.X / BoardWidth, 4),
            y = Math.Round(w.Y / BoardHeight, 4),
            w = Math.Round(w.Width / BoardWidth, 4),
            h = Math.Round(w.Height / BoardHeight, 4),
            code = w.Code,
            label = "",
        }),
    });
}
