using EmulatorPCHub.Core.Models;
using EmulatorPCHub.Library;

namespace EmulatorPCHub.Tests;

public class CoverImportTests
{
    private static GameEntry Game(string id, string title, string? code = null, string path = "") =>
        new() { Id = id, Title = title, GameCode = code, Path = path };

    [Fact]
    public void Images_are_matched_by_id_first_and_then_by_name()
    {
        GameEntry[] games =
        [
            Game("wii", "Mario Kart Wii", "RMCP01"),
            Game("switch", "The Escapists 2", "0100CA100489C000"),
            Game("3ds", "Pokemon Y"),
            Game("ds", "Disney Friends", "AXVD"),
            Game("file", "Anderer Titel", path: @"D:\Spiele\Boomerang Fu [010081A00EE62000][v0].nsp"),
            Game("none", "Splatoon 2"),
        ];
        string[] images =
        [
            @"C:\c\Mario Kart Wii.png",
            @"C:\c\RMCP01.jpg",
            @"C:\c\irgendwas 0100ca100489c000 front.png",
            @"C:\c\Pokémon Y (Europe).webp",
            @"C:\c\xAXVDx.png",
            @"C:\c\Boomerang_Fu.png",
            @"C:\c\Splatoon 3.png",
        ];

        var found = CoverImport.Match(games, images).ToDictionary(m => m.Game.Id, m => Path.GetFileName(m.Image));

        Assert.Equal("RMCP01.jpg", found["wii"]);
        Assert.Equal("irgendwas 0100ca100489c000 front.png", found["switch"]);
        Assert.Equal("Pokémon Y (Europe).webp", found["3ds"]);
        Assert.Equal("Boomerang_Fu.png", found["file"]);
        Assert.False(found.ContainsKey("ds")); // kurze ID mitten im Wort zählt nicht
        Assert.False(found.ContainsKey("none"));
    }

    [Fact]
    public void Importing_replaces_own_language_covers_and_keeps_the_original()
    {
        using var hub = new TempHub();
        var library = new LibraryService(new LibraryDatabase(hub.Paths.LibraryDb), hub.Paths, hub.Config);
        var game = Game("switch:a", "A");
        var images = Path.Combine(hub.Root, "bilder", "unter");
        Directory.CreateDirectory(images);
        var old = Path.Combine(hub.Root, "alt.png");
        File.WriteAllText(old, "alt");
        File.WriteAllText(Path.Combine(images, "A.png"), "neu");
        File.WriteAllText(Path.Combine(images, "notiz.txt"), "kein Bild");
        library.SetCover(game, old, "de");
        Assert.True(library.HasOwnCover(game));

        var match = Assert.Single(CoverImport.Match([game], CoverImport.Images(Path.Combine(hub.Root, "bilder"))));
        library.ImportCover(match.Game, match.Image);

        Assert.Empty(game.Languages.Covers);
        Assert.Equal("neu", File.ReadAllText(game.DisplayCoverPath!));
        Assert.NotNull(library.CoverSourcePath(game));
    }
}
