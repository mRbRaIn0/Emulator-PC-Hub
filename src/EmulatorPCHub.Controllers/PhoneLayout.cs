using System.Text.Json;

namespace EmulatorPCHub.Controllers;

/// <summary>Ein Bedienelement auf dem Handy, in Einheiten eines 216 × 100 großen Bildschirms (quer).</summary>
public sealed record PhoneWidget(string Kind, int Code, double X, double Y, double Width, double Height, string Label = "");

/// <summary>
/// Vorlage des Hubs für „Handy als Controller“. Jede wird als eigenes Layout im Web Controller von PadForge gespeichert und
/// steht dort neben den selbst gebauten („Build Your Own“); die Seite hält jede Gruppe an ihrem Bildschirmrand.
/// </summary>
public sealed record PhoneLayout(string Id, string Name, IReadOnlyList<PhoneWidget> Widgets)
{
    public const double BoardWidth = 216, BoardHeight = 100;

    // Tasten-Codes von PadForge: 0 A, 1 B, 2 X, 3 Y, 4 LB, 5 RB, 6 Back, 7 Start, 10 Guide.
    // Sticks: 0 links, 3 rechts. Trigger-Regler: 2 LT, 5 RT.

    /// <summary>Alle Tasten: links Stick und Steuerkreuz, rechts A/B/X/Y und zweiter Stick, Schultertasten in den Ecken.</summary>
    public static PhoneLayout Touch { get; } = new("epchubtouch", "Hub Touch",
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
    ]);

    /// <summary>
    /// Mario Kart 8 (Switch und Wii U): nur die nötigen Tasten, dafür groß. Beide belegt der Hub nach Position – das A der
    /// Konsole (Gas) ist die rechte Taste des virtuellen Xbox-Controllers (Code 1), ihr B (Bremse) die untere (Code 0).
    /// </summary>
    public static PhoneLayout MarioKart8 { get; } = new("epchubmk8", "Hub Mario Kart 8",
    [
        new("stick", 0, 6, 40, 56, 56),
        new("button", 4, 6, 6, 50, 24, "Item"),
        new("button", 7, 101.5, 6, 13, 13),
        new("button", 5, 160, 6, 50, 24, "Drift"),
        new("button", 3, 146, 38, 24, 24, "Look"),
        new("button", 0, 140, 68, 30, 30, "Brake"),
        new("button", 1, 176, 52, 38, 38, "Gas"),
    ]);

    /// <summary>
    /// Wii Remote mit Nunchuk, nach der Wii-Belegung des Hubs: A = 0, B = RB (5), 1 = 2, 2 = 1, C = LB (4), Z = Regler LT,
    /// Zeiger = rechter Stick, Schütteln = R3 (9).
    /// </summary>
    public static PhoneLayout WiiRemote { get; } = new("epchubwiimote", "Hub Wii Remote",
    [
        new("stick", 0, 4, 44, 46, 46),
        new("button", 4, 4, 6, 34, 18, "C"),
        new("slider", 2, 42, 2, 24, 30),
        new("dpad", 0, 56, 60, 34, 34),
        new("button", 6, 86, 8, 13, 13, "−"),
        new("button", 10, 101.5, 6, 13, 13, "Home"),
        new("button", 7, 117, 8, 13, 13, "+"),
        new("stick", 3, 120, 64, 32, 32),
        new("button", 9, 132, 30, 28, 20, "Shake"),
        new("button", 5, 160, 6, 50, 24, "B"),
        new("button", 0, 170, 40, 34, 34, "A"),
        new("button", 2, 158, 78, 18, 18, "1"),
        new("button", 1, 192, 78, 18, 18, "2"),
    ]);

    /// <summary>Wii U GamePad: Anordnung wie „Hub Touch“ mit Nintendo-Beschriftung (Cemu belegt nach Position). Ohne Touchscreen.</summary>
    public static PhoneLayout GamePad { get; } = new("epchubwiiu", "Hub Wii U GamePad",
        [.. Touch.Widgets.Select(w => w.Kind == "button" ? w with { Label = NintendoLabel(w.Code) } : w)]);

    private static string NintendoLabel(int code) => code switch
    {
        0 => "B", 1 => "A", 2 => "Y", 3 => "X", 4 => "L", 5 => "R", 6 => "−", 7 => "+", 10 => "Home", _ => "",
    };

    public static IReadOnlyList<PhoneLayout> All { get; } = [Touch, MarioKart8, WiiRemote, GamePad];

    /// <summary>Auswahl „mit Motion-Knopf“: nur PadForges eigene Layouts senden Bewegung, selbst gebaute und unsere nicht.</summary>
    public const string MotionChoice = "motion";
    public const string MotionPage = "controller.html?layout=switchpro";

    /// <summary>Seite des Web Controllers, die die Vorlage <paramref name="id"/> zeigt.</summary>
    public static string PageFor(string id) => "custom.html?id=" + Uri.EscapeDataString(id);

    /// <summary>So erwartet PadForge ein Layout: Lage und Größe als Anteile der Breite bzw. Höhe.</summary>
    public string ToJson() => JsonSerializer.Serialize(new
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
            label = w.Label,
        }),
    });
}
