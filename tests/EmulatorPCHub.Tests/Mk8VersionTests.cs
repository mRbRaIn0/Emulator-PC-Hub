using EmulatorPCHub.Core.Models;
using EmulatorPCHub.Emulation.Switch;
using EmulatorPCHub.Library;
using EmulatorPCHub.Mods;

namespace EmulatorPCHub.Tests;

public class Mk8VersionTests
{
    private const string Tid = "0100152000022000";

    [Fact]
    public void Eden_selects_one_update_version_and_keeps_other_disabled_entries()
    {
        using var hub = new TempHub();
        hub.File("integrations/switch/eden.exe");
        Directory.CreateDirectory(Path.Combine(hub.Root, "integrations", "switch", "user"));
        var eden = new EdenAdapter(hub.Paths, hub.Config);
        var id = Convert.ToUInt64(Tid, 16).ToString();
        eden.EditConfig(ini =>
        {
            ini.SetRaw("DisabledAddOns", "size", "1");
            ini.Set("DisabledAddOns", @"1\title_id", id);
            ini.SetRaw("DisabledAddOns", @"1\disabled\size", "1");
            ini.Set("DisabledAddOns", @"1\disabled\1\d", "SomeMod");
            return true;
        });

        eden.SelectUpdateVersion(Tid, 1245184, [1245184, 1441792]);
        var ini = EdenIni.Load(eden.ConfigFile);
        Assert.Equal("1", ini.Get("DisabledAddOns", "size"));
        Assert.Equal("2", ini.Get("DisabledAddOns", @"1\disabled\size"));
        Assert.Equal("SomeMod", ini.Get("DisabledAddOns", @"1\disabled\1\d"));
        Assert.Equal("Update@1441792", ini.Get("DisabledAddOns", @"1\disabled\2\d"));

        eden.SelectUpdateVersion(Tid, 1441792, [1245184, 1441792]);
        ini = EdenIni.Load(eden.ConfigFile);
        Assert.Equal("Update@1245184", ini.Get("DisabledAddOns", @"1\disabled\2\d"));
    }

    [Fact]
    public async Task Each_version_keeps_its_own_save_and_ctgp_gets_303()
    {
        using var hub = new TempHub();
        hub.File("integrations/switch/eden.exe");
        var save = Path.Combine(hub.Root, "integrations", "switch", "user", "nand", "user", "save", "0000000000000000", "AAAA", Tid, "userdata.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(save)!);
        File.WriteAllText(save, "stand-400");
        hub.File("games/Mario Kart 8 Deluxe - Update 3.0.3 [0100152000022800][v1245184].nsp", Fake.Nsp("a.nca"));
        hub.File("games/Mario Kart 8 Deluxe - Update 4.0.0 [0100152000022800][v1441792].nsp", Fake.Nsp("b.nca"));

        var eden = new EdenAdapter(hub.Paths, hub.Config);
        var library = new LibraryService(new LibraryDatabase(hub.Paths.LibraryDb), hub.Paths, hub.Config);
        library.Refresh([new ScanRoot(Path.Combine(hub.Root, "games"), HubPlatform.Switch)], TestContext.Current.CancellationToken);
        var service = new MarioKart8DeluxeService(new SwitchModManager(hub.Paths, hub.Backups, () => eden), () => eden, library, hub.Backups);

        Assert.Equal("3.0.3", MarioKart8DeluxeService.VersionText(service.UpdateFor(PresetKind.CtgpDeluxe, null)));
        Assert.Equal("4.0.0", MarioKart8DeluxeService.VersionText(service.UpdateFor(PresetKind.Vanilla, null)));
        Assert.Equal("3.0.3", MarioKart8DeluxeService.VersionText(service.UpdateFor(PresetKind.Custom, "3.0.3")));

        var vanilla = new GamePreset { Id = "v", Name = "Vanilla", Kind = PresetKind.Vanilla };
        var old = new GamePreset { Id = "c", Name = "Custom", Kind = PresetKind.Custom };

        // erster Start von 3.0.3: beginnt mit einer Kopie, der 4.0.0-Stand wird weggelegt
        await service.ApplyPresetAsync(old, [], customVersion: "3.0.3");
        Assert.Equal("stand-400", File.ReadAllText(save));
        File.WriteAllText(save, "stand-303");

        await service.ApplyPresetAsync(vanilla, []);
        Assert.Equal("stand-400", File.ReadAllText(save));

        await service.ApplyPresetAsync(old, [], customVersion: "3.0.3");
        Assert.Equal("stand-303", File.ReadAllText(save));
    }
}
