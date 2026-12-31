using EmulatorPCHub.Core.Models;
using EmulatorPCHub.Library;
using EmulatorPCHub.Mods;

namespace EmulatorPCHub.Tests;

public class PlayerCountTests
{
    [Theory]
    [InlineData("4", "4", 4)]
    [InlineData(" 1 - 4 ", "1-4", 4)]
    [InlineData("2–16", "2-16", 16)]
    [InlineData("3-3", "3", 3)]
    [InlineData("", "", 0)]
    public void Accepts_counts_and_ranges(string input, string expected, int max)
    {
        Assert.True(PlayerCount.TryNormalize(input, out var players));
        Assert.Equal(expected, players);
        Assert.Equal(max, PlayerCount.Max(players));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("4-1")]
    [InlineData("bis 4")]
    [InlineData("1-4-8")]
    public void Rejects_anything_else(string input) => Assert.False(PlayerCount.TryNormalize(input, out _));

    [Theory]
    [InlineData("4.0.0", "1-8")]
    [InlineData("3.0.3", "1-4")]
    [InlineData(null, "1-4")]
    public void Mario_Kart_8_Deluxe_depends_on_the_game_version(string? version, string expected) =>
        Assert.Equal(expected, MarioKart8DeluxeService.PlayersForVersion(version));

    [Fact]
    public void Player_count_is_stored_with_the_game()
    {
        using var hub = new TempHub();
        var db = new LibraryDatabase(hub.Paths.LibraryDb);
        db.Upsert(new GameEntry { Id = "a", Title = "A", Players = "1-4" });
        Assert.Equal("1-4", new LibraryDatabase(hub.Paths.LibraryDb).LoadGames().Single().Players);
    }
}
