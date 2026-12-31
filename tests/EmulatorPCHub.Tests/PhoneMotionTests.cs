using System.Xml.Linq;
using EmulatorPCHub.Controllers;
using EmulatorPCHub.Core.Input;
using EmulatorPCHub.Core.Models;
using EmulatorPCHub.Emulation;
using EmulatorPCHub.Emulation.Input;

namespace EmulatorPCHub.Tests;

public class PhoneMotionTests
{
    private static ResolvedPlayer Player(int number, ControllerKind kind) =>
        new(number, new ControllerDescriptor { Key = "k" + number, Name = "n", Kind = kind }, PlayerMode.Native, EmulatedPad.Wiimote, "");

    [Fact]
    public void Only_xbox_pads_take_motion_from_the_server_in_player_order()
    {
        var setup = new InputSetup { MotionPort = 26760 };
        setup.Players.AddRange([Player(1, ControllerKind.PlayStation5), Player(2, ControllerKind.Xbox), Player(3, ControllerKind.Xbox)]);

        Assert.Null(setup.MotionPadFor(setup.Players[0])); // hat einen eigenen Sensor
        Assert.Equal(0, setup.MotionPadFor(setup.Players[1]));
        Assert.Equal(1, setup.MotionPadFor(setup.Players[2]));

        var off = new InputSetup();
        off.Players.Add(Player(1, ControllerKind.Xbox));
        Assert.Null(off.MotionPadFor(off.Players[0]));
    }

    [Fact]
    public void Switch_and_Wii_read_the_phones_motion_from_the_server()
    {
        var setup = new InputSetup { MotionPort = 26760 };
        var pad = new ControllerDescriptor
        {
            Key = "x", Name = "Xbox", Kind = ControllerKind.Xbox,
            SdlGuid = "030000005e040000130b000000007200", SdlMapping = "a:b0,leftx:a0,lefty:a1",
        };
        setup.Players.Add(new ResolvedPlayer(1, pad, PlayerMode.Native, EmulatedPad.SwitchPro, ""));
        var eden = new EmulatorPCHub.Emulation.Switch.EdenIni();
        EdenInputWriter.Write(eden, setup);
        Assert.Equal("engine:cemuhookudp,motion:0,pad:0,port:26760,guid:0000000000000000000000007f000001",
            eden.Get("Controls", "player_0_motionleft")!.Trim('"'));
        Assert.Equal("true", eden.Get("Controls", "enable_udp_controller"));

        using var hub = new TempHub();
        var dir = Path.Combine(hub.Root, "dolphin");
        var config = Path.Combine(dir, "Config");
        Directory.CreateDirectory(config);
        File.WriteAllText(Path.Combine(config, "DSUClient.ini"), "[Server]\nEntries = Mein:192.168.0.2:26760;\n");
        var wii = new InputSetup { MotionPort = 26760 };
        wii.Players.Add(new ResolvedPlayer(1, pad, PlayerMode.Native, EmulatedPad.Wiimote, ""));
        var writer = new DolphinInputWriter(dir, null);
        var game = new GameEntry { Id = "g", Title = "Wii Sports", Platform = HubPlatform.Wii };
        writer.Apply(wii, game);
        writer.Apply(wii, game); // zweimal: der Eintrag darf sich nicht verdoppeln

        var wiimote = File.ReadAllText(Path.Combine(config, "WiimoteNew.ini"));
        Assert.Contains("Buttons/B = `Trigger R` | `Shoulder R`", wiimote); // Taste B der Vorlage „Hub Wii Remote“
        Assert.Contains("IMUAccelerometer/Up = `DSUClient/0/PadForge:Accel Up`", wiimote);
        Assert.Contains("IMUGyroscope/Yaw Right = `DSUClient/0/PadForge:Gyro Yaw Right`", wiimote);
        Assert.Contains("Entries = Mein:192.168.0.2:26760;PadForge:127.0.0.1:26760;\r\n",
            File.ReadAllText(Path.Combine(config, "DSUClient.ini")).ReplaceLineEndings("\r\n"));
    }

    [Fact]
    public void Wii_U_player_one_is_the_GamePad_with_motion_from_the_server()
    {
        var pad = new ControllerDescriptor { Key = "x", Name = "Xbox", Kind = ControllerKind.Xbox, XInputIndex = 0 };
        var game = new GameEntry { Id = "g", Title = "Nintendo Land", Platform = HubPlatform.WiiU };
        Assert.Equal(EmulatedPad.WiiUGamePad, CompatibilityPolicy.DefaultPad(EmulatorIds.Cemu, game, pad, 1));
        Assert.Equal(EmulatedPad.WiiUPro, CompatibilityPolicy.DefaultPad(EmulatorIds.Cemu, game, pad, 2));

        var doc = CemuInputWriter.BuildProfile(new ResolvedPlayer(1, pad, PlayerMode.Native, EmulatedPad.WiiUGamePad, ""), true,
            motion: (0, 26760));
        Assert.Equal("Wii U GamePad", doc.Root!.Element("type")!.Value);
        var controllers = doc.Root.Elements("controller").ToList();
        var ids = controllers[0].Element("mappings")!.Elements("entry").Select(e => (int)e.Element("mapping")!).ToList();
        Assert.Contains(11, ids); // Steuerkreuz hoch beim GamePad (beim Pro Controller 12)
        Assert.Contains(24, ids); // rechter Stick rechts
        Assert.DoesNotContain(25, ids);
        Assert.Equal("DSUController", controllers[1].Element("api")!.Value);
        Assert.Equal("true", controllers[1].Element("motion")!.Value);
    }

    [Fact]
    public void Switching_the_phone_on_enables_the_motion_server()
    {
        var app = new XElement("AppSettings");
        PadForgeService.ApplyHubSettings(app, webController: null);
        Assert.Null(app.Element("EnableDsuMotionServer"));
        PadForgeService.ApplyHubSettings(app, webController: true);
        Assert.Equal("true", app.Element("EnableDsuMotionServer")!.Value);
    }
}
