using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;
using EmulatorPCHub.Controllers;
using EmulatorPCHub.Core;
using EmulatorPCHub.Core.Config;
using EmulatorPCHub.Core.Net;
using EmulatorPCHub.Emulation.Switch;
using EmulatorPCHub.Emulation.WiiCompiled;
using EmulatorPCHub.UI.Services;

namespace EmulatorPCHub.Tests;

public class PadForgeSettingsTests
{
    [Fact]
    public void Hub_settings_switch_the_web_controller_only_on_request()
    {
        var app = new XElement("AppSettings", new XElement("EnableWebController", "true"), new XElement("WebControllerPort", "9000"));

        PadForgeService.ApplyHubSettings(app, webController: null);
        Assert.Equal("true", app.Element("EnableWebController")!.Value);
        Assert.Equal("true", app.Element("EnableExternalControl")!.Value);
        Assert.Equal("true", app.Element("StartMinimized")!.Value);

        PadForgeService.ApplyHubSettings(app, webController: false);
        Assert.Equal("false", app.Element("EnableWebController")!.Value);
        Assert.Single(app.Elements("EnableWebController"));
        Assert.Equal(9000, PadForgeService.ReadWebControllerPort(app));
    }

    [Theory]
    [InlineData("EnableExternalControl", true)] // bis PadForge 4
    [InlineData("EnableAutomation", true)]      // ab PadForge 6
    [InlineData("StartMinimized", false)]
    public void Control_is_recognised_in_old_and_new_settings(string element, bool expected) =>
        Assert.Equal(expected, PadForgeService.IsControlEnabled(new XElement("AppSettings", new XElement(element, "true"))));

    [Theory]
    [InlineData(null, 8080)]
    [InlineData("", 8080)]
    [InlineData("70000", 8080)]
    [InlineData("8443", 8443)]
    public void Web_controller_port_has_a_default(string? value, int expected)
    {
        var app = new XElement("AppSettings", value == null ? null : new XElement("WebControllerPort", value));
        Assert.Equal(expected, PadForgeService.ReadWebControllerPort(app));
        Assert.Equal(8080, PadForgeService.ReadWebControllerPort(null));
    }

    [Fact]
    public void Hub_start_switches_the_phone_controller_off_when_PadForge_is_not_running()
    {
        using var hub = new TempHub();
        var padForge = new PadForgeService(hub.Paths);
        Assert.SkipWhen(padForge.IsRunning, "PadForge läuft auf diesem PC");
        new ControllerProfileStore(hub.Paths).PhoneController = true;
        var phone = new PhoneControllerService(padForge, new ControllerProfileStore(hub.Paths));

        phone.ResetAtStartup();

        Assert.Equal(PhoneStatus.Off, phone.Status);
        Assert.False(new ControllerProfileStore(hub.Paths).PhoneController);
    }

    [Fact]
    public async Task Without_PadForge_the_phone_controller_reports_it_and_remembers_the_switch()
    {
        using var hub = new TempHub();
        var profiles = new ControllerProfileStore(hub.Paths);
        var phone = new PhoneControllerService(new PadForgeService(hub.Paths), profiles);
        Assert.Equal(PhoneStatus.Off, phone.Status);

        Assert.Equal(PhoneStatus.NotInstalled, await phone.EnableAsync(TestContext.Current.CancellationToken));
        Assert.True(new ControllerProfileStore(hub.Paths).PhoneController);

        Assert.True(await phone.DisableAsync(TestContext.Current.CancellationToken));
        Assert.Equal(PhoneStatus.Off, phone.Status);
        Assert.False(new ControllerProfileStore(hub.Paths).PhoneController);
    }
}

public class WebControllerProbeTests
{
    /// <summary>Mini-Webserver auf 127.0.0.1; mit Zertifikat spricht er HTTPS wie PadForge.</summary>
    private static (int Port, TcpListener Listener) Serve(string body, X509Certificate2? certificate,
        System.Collections.Concurrent.ConcurrentQueue<string>? requests = null)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(); }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException) { return; }
                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        try
                        {
                            Stream stream = client.GetStream();
                            if (certificate != null)
                            {
                                var tls = new SslStream(stream);
                                await tls.AuthenticateAsServerAsync(certificate);
                                stream = tls;
                            }
                            var buffer = new byte[4096];
                            var read = await stream.ReadAsync(buffer);
                            requests?.Enqueue(Encoding.UTF8.GetString(buffer, 0, read).Split('\r')[0]);
                            var bytes = Encoding.UTF8.GetBytes(body);
                            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                            await stream.WriteAsync(head);
                            await stream.WriteAsync(bytes);
                            await stream.FlushAsync();
                        }
                        catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException) { }
                    }
                });
            }
        });
        return (((IPEndPoint)listener.LocalEndpoint).Port, listener);
    }

    private static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=PadForge", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Windows kann mit dem flüchtigen Schlüssel kein TLS – einmal durch PKCS#12
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
    }

    [Fact]
    public async Task Recognises_the_web_controller_over_https_and_http()
    {
        var ct = TestContext.Current.CancellationToken;
        using var certificate = SelfSigned();
        var (tlsPort, tls) = Serve("<title>PadForge</title>", certificate);
        var (plainPort, plain) = Serve("<title>PadForge</title>", null);
        var (otherPort, other) = Serve("<title>Etwas anderes</title>", null);
        try
        {
            Assert.Equal("https", await PadForgeService.ProbeWebControllerAsync(tlsPort, ct));
            Assert.Equal("http", await PadForgeService.ProbeWebControllerAsync(plainPort, ct));
            Assert.Null(await PadForgeService.ProbeWebControllerAsync(otherPort, ct)); // fremdes Programm auf dem Port
        }
        finally
        {
            tls.Stop();
            plain.Stop();
            other.Stop();
        }
        Assert.Null(await PadForgeService.ProbeWebControllerAsync(plainPort, ct)); // niemand hört
    }

    [Fact]
    public async Task Missing_templates_are_saved_and_own_ones_are_listed()
    {
        var ct = TestContext.Current.CancellationToken;
        var missing = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var present = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var (emptyPort, empty) = Serve("[]", null, missing);
        var stored = string.Join(",", PhoneLayout.All.Select(l => $"{{\"id\":\"{l.Id}\",\"name\":\"{l.Name}\"}}"));
        var (fullPort, full) = Serve($"[{stored},{{\"id\":\"c1\",\"name\":\"Meine Vorlage\"}}]", null, present);
        try
        {
            var created = await PadForgeService.SyncPhoneLayoutsAsync("http", emptyPort, ct);
            Assert.Equal(PhoneLayout.All.Select(l => l.Id), created!.Select(l => l.Id));
            var listed = await PadForgeService.SyncPhoneLayoutsAsync("http", fullPort, ct);
            Assert.Contains(("c1", "Meine Vorlage"), listed!);
        }
        finally
        {
            empty.Stop();
            full.Stop();
        }
        Assert.Equal(PhoneLayout.All.Count, missing.Count(r => r.StartsWith("POST /api/custom-layouts", StringComparison.Ordinal)));
        Assert.DoesNotContain(present, r => r.StartsWith("POST", StringComparison.Ordinal)); // umgebaute Vorlagen bleiben
        Assert.Null(await PadForgeService.SyncPhoneLayoutsAsync("http", emptyPort, ct)); // niemand hört mehr
    }

    [Fact]
    public void Templates_fit_the_screen_without_overlaps()
    {
        foreach (var layout in PhoneLayout.All)
        {
            var all = layout.Widgets;
            foreach (var w in all)
            {
                Assert.True(w.X >= 0 && w.Y >= 0 && w.X + w.Width <= PhoneLayout.BoardWidth && w.Y + w.Height <= PhoneLayout.BoardHeight,
                    $"{layout.Name}: {w.Kind} {w.Code} ragt über den Rand");
                Assert.True(w.Label.Length <= 12);
            }
            for (var i = 0; i < all.Count; i++)
            for (var j = i + 1; j < all.Count; j++)
            {
                var (a, b) = (all[i], all[j]);
                Assert.False(a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height,
                    $"{layout.Name}: {a.Kind} {a.Code} überlappt {b.Kind} {b.Code}");
            }
            Assert.True(layout.Id.All(char.IsAsciiLetterOrDigit));
            Assert.Contains("\"aspect\":2.16", layout.ToJson());
        }
        // Alle Tasten eines Xbox-Controllers, die ein Spiel braucht
        foreach (var code in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 10 })
            Assert.Single(PhoneLayout.Touch.Widgets, w => w.Kind == "button" && w.Code == code);
        Assert.Equal(2, PhoneLayout.Touch.Widgets.Count(w => w.Kind == "stick"));
        Assert.Equal(2, PhoneLayout.Touch.Widgets.Count(w => w.Kind == "slider"));
        Assert.Equal("Gas", PhoneLayout.MarioKart8.Widgets.Single(w => w.Kind == "button" && w.Code == 1).Label);
    }

    [Fact]
    public void Picks_the_home_network_address()
    {
        Assert.Equal("192.168.1.20", LanAddress.Pick(
        [
            new("172.20.0.1", false, false, "vEthernet (WSL)"),
            new("10.8.0.5", true, true, "TAP-Windows VPN Adapter"),
            new("169.254.3.4", true, true, "Ethernet"),
            new("192.168.1.20", true, true, "WLAN Intel Wi-Fi"),
        ]));
        Assert.Equal("10.8.0.5", LanAddress.Pick([new("10.8.0.5", true, true, "VPN")]));
        Assert.Null(LanAddress.Pick([new("192.168.56.1", true, false, "VirtualBox Host-Only")]));
        Assert.Equal("https://192.168.1.20:8080/", PhoneControllerService.BuildUrl("https", "192.168.1.20", 8080));
    }
}

public class V16FixTests
{
    [Theory]
    [InlineData(true, "--download-retro-wfc-payload")]
    [InlineData(false, "--skip-retro-wfc-payload")]
    public void WiiCompiled_setup_always_names_a_retro_wfc_mode(bool download, string expected)
    {
        var args = WiiCompiledAdapter.SetupArguments("game.rvz", "Install", "RetroRewind6", download);
        Assert.Contains(expected, args);
        Assert.Contains("--retro-dir", args);
    }

    [Fact]
    public void WiiCompiled_setup_without_retro_rewind_names_no_mode() =>
        Assert.DoesNotContain(WiiCompiledAdapter.SetupArguments("game.rvz", "Install", null, true), a => a.Contains("retro"));

    [Fact]
    public void Newer_Eden_user_link_is_repaired_after_the_hub_folder_moved()
    {
        using var hub = new TempHub();
        hub.File(@"integrations\switch\user\keys\prod.keys", [1]);
        hub.File(@"integrations\switch-next\eden.exe");
        var link = Path.Combine(hub.Root, "integrations", "switch-next", "user");
        var adapter = new EdenAdapter(hub.Paths, hub.Config, hub.Backups);

        adapter.RepairNewerEdenUserLink(); // fehlt → anlegen
        Assert.True(File.Exists(Path.Combine(link, "keys", "prod.keys")));

        // Verknüpfung zeigt ins Leere (Ordner verschoben)
        Directory.Delete(link);
        var old = Path.Combine(hub.Root, "alter-ort");
        Directory.CreateDirectory(old);
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{old}\"") { CreateNoWindow = true })!)
            p.WaitForExit();
        Directory.Delete(old);

        adapter.RepairNewerEdenUserLink();
        Assert.True(File.Exists(Path.Combine(link, "keys", "prod.keys")));
        Assert.True(File.Exists(Path.Combine(hub.Root, "integrations", "switch", "user", "keys", "prod.keys")));
        Directory.Delete(link); // Link vor dem Aufräumen lösen
    }

    [Fact]
    public void Retro_Rewind_is_found_after_Wheel_Wizard_moved_it()
    {
        using var hub = new TempHub();
        hub.File(@"integrations\wheelwizard\WheelWizard.exe");
        hub.File(@"integrations\wheelwizard\portable-ww.txt");
        var ww = new EmulatorPCHub.Emulation.WheelWizard.WheelWizardIntegration(hub.Paths, hub.Config);
        var user = Path.Combine(hub.Root, "User");
        hub.File(@"integrations\wheelwizard\CT-MKWII\RetroRewind\riivolution\RetroRewind6.xml");
        hub.File(@"integrations\wheelwizard\CT-MKWII\RetroRewind\RetroRewind6\version.txt", "6.12.8"u8.ToArray());

        var rr = EmulatorPCHub.Emulation.Dolphin.RetroRewindLayout.Find(user, ww.DataFolder());
        Assert.NotNull(rr);
        Assert.EndsWith(@"CT-MKWII\RetroRewind", rr.RootFolder);

        // Liegt zusätzlich eine neuere Version bei Dolphin, gilt diese
        hub.File(@"User\Load\Riivolution\WheelWizard\riivolution\RetroRewind6.xml");
        hub.File(@"User\Load\Riivolution\WheelWizard\RetroRewind6\version.txt", "6.14.3"u8.ToArray());
        Assert.Equal("6.14.3", EmulatorPCHub.Emulation.Dolphin.RetroRewindLayout.Find(user, ww.DataFolder())!.Version);
    }

    [Fact]
    public void WiiCompiled_follows_the_moved_Retro_Rewind_folder()
    {
        using var hub = new TempHub();
        hub.File(@"integrations\wheelwizard\WheelWizard.exe");
        hub.File(@"integrations\wheelwizard\portable-ww.txt");
        hub.File(@"integrations\wheelwizard\CT-MKWII\RetroRewind\RetroRewind6\version.txt", "6.12.8"u8.ToArray());
        var ww = new EmulatorPCHub.Emulation.WheelWizard.WheelWizardIntegration(hub.Paths, hub.Config);
        var config = hub.File(@"integrations\wiicompiled\UserData\Config.toml",
            "[paths]\r\ndvd_root = \"../Install\"\r\nretro_rewind_root = \"X:\\\\alt\\\\RetroRewind6\"\r\n"u8.ToArray());
        var adapter = new WiiCompiledAdapter(hub.Paths, hub.Config, ww);
        var root = Path.Combine(hub.Root, "integrations", "wiicompiled");

        adapter.RepairRetroRewindPath(root);
        var moved = Path.Combine(ww.DataFolder(), "RetroRewind", "RetroRewind6");
        var text = File.ReadAllText(config);
        Assert.Contains($"retro_rewind_root = \"{moved.Replace(@"\", @"\\")}\"", text);
        Assert.Contains("dvd_root = \"../Install\"", text);

        adapter.RepairRetroRewindPath(root); // vorhandener Pfad bleibt
        Assert.Equal(text, File.ReadAllText(config));
    }

    [Fact]
    public void Newer_Eden_keeps_its_own_user_folder()
    {
        using var hub = new TempHub();
        hub.File(@"integrations\switch\user\keys\prod.keys", [1]);
        var own = hub.File(@"integrations\switch-next\user\eigene.txt", [1]);
        new EdenAdapter(hub.Paths, hub.Config, hub.Backups).RepairNewerEdenUserLink();
        Assert.True(File.Exists(own));
        Assert.Null(new DirectoryInfo(Path.GetDirectoryName(own)!).LinkTarget);
    }
}

[Collection("Language")]
public class PhoneControllerTextTests : IDisposable
{
    public void Dispose() => HubLanguage.Apply(new UiConfig { PrimaryLanguage = "de", SecondaryLanguage = "en" });

    [Fact]
    public void New_texts_are_translated()
    {
        HubLanguage.Apply(new UiConfig { PrimaryLanguage = "en", SecondaryLanguage = "de" });
        foreach (var text in new[]
        {
            "Handy als Controller",
            "Android und iPhone ohne App: Das Handy zeigt im Browser ein Gamepad, am PC ist es ein weiterer Controller.",
            "Dafür braucht der Hub PadForge (Komponenten → PadForge).",
            "Jetzt starten",
            "Nur im eigenen Heimnetz verwenden. Vibration geht auf Android, nicht auf dem iPhone. " +
            "Touchscreen und Bewegungssteuerung der Konsolen übernimmt das Handy nicht.",
            "PadForge läuft, aber der Web Controller antwortet nicht. In PadForge unter Extras → Web-Controller einschalten.",
            "PadForge muss neu starten: bitte im Infobereich beenden und dann „Jetzt starten“ wählen.",
            "Kein Netzwerk gefunden – PC und Handy müssen im selben WLAN/LAN sein.",
            "PadForge läuft noch nicht. Beim Start fragt Windows nach Admin-Rechten.",
            "1. Handy ins selbe WLAN bringen und den Code mit der Kamera scannen.",
            "2. Die Zertifikatswarnung im Browser einmal bestätigen.",
            "3. Jede Vorlage einmal in PadForge zuweisen: „Xbox #1“ → „Gerät hinzufügen“ → Name der Vorlage (ohne Xbox-Controller: „Geräte“ → „Verwenden“ → „Xbox“).",
            "Switch Pro mit Motion-Knopf",
            "Bewegungsspiele (Switch, Wii): „Switch Pro mit Motion-Knopf“ wählen, am Handy unten rechts auf „Motion“ tippen und erlauben.",
            "QR-Code öffnet",
            "Startseite (alle Vorlagen)",
            "Eigene Vorlage: auf der Startseite am Handy „More Layouts“ → „Build Your Own“. Sie ist für alle Handys an diesem PC da und steht hier in der Auswahl.",
            "Tasten anders anordnen: am Handy auf das Stift-Symbol tippen, verschieben und speichern.",
            "Lädt die Seite nicht: prüfen, ob die Windows-Firewall PadForge erlaubt.",
            "Handy-Controller bereit",
            "PadForge ließ sich nicht beenden – bitte im Infobereich schließen, sonst bleibt der Server im Netz offen.",
            "Handy-Controller nicht bereit",
            "Retro Rewind online spielen?",
            "Mit Onlinespiel",
            "Ohne Onlinespiel",
            "PadForge läuft, das Fenster ließ sich aber nicht öffnen. Klicke das PadForge-Symbol im Infobereich (unten rechts) an. ",
            "Hilft das nicht: PadForge im Task-Manager beenden und unter Komponenten auf den neuesten Stand bringen.",
        })
        {
            var english = Loc.T(text);
            Assert.NotEqual(text, english);
            Assert.DoesNotContain(english, c => "äöüÄÖÜß".Contains(c));
        }
    }
}
