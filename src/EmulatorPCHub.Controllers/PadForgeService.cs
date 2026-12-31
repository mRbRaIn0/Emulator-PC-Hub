using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using EmulatorPCHub.Core;
using EmulatorPCHub.Core.Logging;

namespace EmulatorPCHub.Controllers;

public sealed record PadForgeStatus(bool Installed, bool Running, bool ExternalControlEnabled, bool FirstRunDone, string? Version, string? ExePath);

/// <summary>
/// Optionale Kompatibilitätsschicht über PadForge (github.com/hifihedgehog/PadForge):
/// Remapping und virtuelle Xbox-Controller für Spiele, die einen Controller nicht direkt unterstützen.
/// Der Hub startet PadForge bei Bedarf im Hintergrund und schaltet Profile über dessen lokale
/// Named Pipe „PadForge.Control“ (Befehle <c>activate &lt;Profil&gt;</c>, <c>deactivate</c>, <c>query</c>).
/// </summary>
public sealed class PadForgeService
{
    public const string PipeName = "PadForge.Control";
    private readonly AppPaths _paths;
    // Nur ein Start gleichzeitig: während der Admin-Abfrage gibt es noch keinen Prozess, ein zweiter Aufruf würde ein zweites PadForge starten
    private readonly SemaphoreSlim _start = new(1, 1);

    public PadForgeService(AppPaths paths)
    {
        _paths = paths;
    }

    public string Folder => _paths.IntegrationDir("padforge");
    public string? ExePath => File.Exists(Path.Combine(Folder, "PadForge.exe")) ? Path.Combine(Folder, "PadForge.exe") : null;
    public string SettingsFile => Path.Combine(Folder, "PadForge.xml");
    private string FirstRunMarker => Path.Combine(Folder, "hub-firstrun.txt");

    public bool IsRunning => Process.GetProcessesByName("PadForge").Length > 0;

    public PadForgeStatus Status()
    {
        var exe = ExePath;
        string? version = null;
        var marker = Path.Combine(Folder, "hub-version.txt");
        if (File.Exists(marker))
            version = File.ReadAllText(marker).Trim();
        return new PadForgeStatus(exe != null, IsRunning, IsControlEnabled(ReadAppSettings()), File.Exists(FirstRunMarker), version, exe);
    }

    private XElement? ReadAppSettings()
    {
        try
        {
            return File.Exists(SettingsFile) ? XDocument.Load(SettingsFile).Root?.Element("AppSettings") : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool IsTrue(XElement? app, string name) =>
        string.Equals(app?.Element(name)?.Value, "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Darf der Hub PadForge steuern? Bis PadForge 4 heißt der Schalter <c>EnableExternalControl</c>; PadForge 6 übernimmt ihn
    /// beim Laden als „Automation“ (<c>EnableAutomation</c>) und schreibt den alten nicht mehr zurück.
    /// </summary>
    public static bool IsControlEnabled(XElement? appSettings) =>
        IsTrue(appSettings, "EnableAutomation") || IsTrue(appSettings, "EnableExternalControl");

    /// <summary>
    /// Stellt in PadForge.xml ein: externe Steuerung an, minimiert/in den Infobereich starten.
    /// Nur wenn PadForge nicht läuft (sonst überschreibt es die Datei beim Beenden).
    /// </summary>
    public bool ConfigureForHub(bool? webController = null)
    {
        if (IsRunning || ExePath == null)
            return false;
        try
        {
            XDocument doc;
            if (File.Exists(SettingsFile))
            {
                File.Copy(SettingsFile, SettingsFile + ".hub-backup", overwrite: true);
                doc = XDocument.Load(SettingsFile);
            }
            else
            {
                doc = new XDocument(new XElement("PadForgeSettings"));
            }
            var root = doc.Root!;
            var app = root.Element("AppSettings");
            if (app == null)
                root.Add(app = new XElement("AppSettings"));
            ApplyHubSettings(app, webController);
            doc.Save(SettingsFile);
            HubLog.Info("PadForge für den Hub konfiguriert (externe Steuerung, minimiert starten)");
            return true;
        }
        catch (Exception ex)
        {
            HubLog.Warn("PadForge.xml konnte nicht angepasst werden", ex);
            return false;
        }
    }

    /// <summary>
    /// Die Einstellungen, die der Hub braucht. <paramref name="webController"/> schaltet zusätzlich den Web Controller
    /// (Handy als Controller) ein oder aus; null lässt ihn, wie er ist.
    /// </summary>
    public static void ApplyHubSettings(XElement appSettings, bool? webController)
    {
        void Set(string name, string value)
        {
            var e = appSettings.Element(name);
            if (e == null) appSettings.Add(new XElement(name, value));
            else e.Value = value;
        }
        Set("EnableExternalControl", "true");
        Set("StartMinimized", "true");
        Set("MinimizeToTray", "true");
        Set("CloseToTray", "true");
        if (webController is { } on)
            Set("EnableWebController", on ? "true" : "false");
        // Die Bewegung des Handys erreicht die Emulatoren nur über den Motion-Server (DSU, hört nur auf diesem PC)
        if (webController == true)
            Set("EnableDsuMotionServer", "true");
    }

    public const int DefaultWebControllerPort = 8080;

    /// <summary>Port des Web Controllers laut PadForge.xml.</summary>
    public int WebControllerPort => ReadWebControllerPort(ReadAppSettings());

    public static int ReadWebControllerPort(XElement? appSettings) =>
        int.TryParse(appSettings?.Element("WebControllerPort")?.Value, out var port) && port is > 0 and <= 65535
            ? port
            : DefaultWebControllerPort;

    public const int DefaultMotionServerPort = 26760;

    /// <summary>Port des Motion-Servers (DSU) laut PadForge.xml.</summary>
    public int MotionServerPort =>
        int.TryParse(ReadAppSettings()?.Element("DsuMotionServerPort")?.Value, out var port) && port is > 0 and <= 65535
            ? port
            : DefaultMotionServerPort;

    /// <summary>Ist der Motion-Server in PadForge.xml eingeschaltet?</summary>
    public bool MotionServerConfigured => IsTrue(ReadAppSettings(), "EnableDsuMotionServer");

    /// <summary>Ist der Web Controller in PadForge.xml eingeschaltet?</summary>
    public bool WebControllerConfigured => IsTrue(ReadAppSettings(), "EnableWebController");

    /// <summary>
    /// Fragt den Web Controller auf diesem PC ab: „https“, „http“ oder null, wenn dort keiner antwortet.
    /// Das selbst signierte Zertifikat wird nur für die eigene Loopback-Adresse akzeptiert.
    /// </summary>
    public static async Task<string?> ProbeWebControllerAsync(int port, CancellationToken ct = default)
    {
        foreach (var scheme in new[] { "https", "http" })
        {
            using var http = LoopbackClient();
            try
            {
                var page = await http.GetStringAsync($"{scheme}://127.0.0.1:{port}/", ct);
                if (page.Contains("PadForge", StringComparison.OrdinalIgnoreCase))
                    return scheme;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
            {
            }
        }
        return null;
    }

    private static HttpClient LoopbackClient() => new(new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = (request, _, _, _) => request.RequestUri?.IsLoopback == true,
        UseProxy = false,
    })
    {
        Timeout = TimeSpan.FromSeconds(3),
    };

    /// <summary>
    /// Legt fehlende Vorlagen des Hubs (<see cref="PhoneLayout.All"/>) im laufenden Web Controller an und liefert alle dort
    /// gespeicherten, auch die selbst gebauten. Am Handy umgebaute bleiben, wie sie sind. Null, wenn das nicht klappt.
    /// </summary>
    public static async Task<IReadOnlyList<(string Id, string Name)>?> SyncPhoneLayoutsAsync(string scheme, int port, CancellationToken ct = default)
    {
        using var http = LoopbackClient();
        var url = $"{scheme}://127.0.0.1:{port}/api/custom-layouts";
        try
        {
            using var doc = JsonDocument.Parse(await http.GetStringAsync(url, ct));
            var layouts = doc.RootElement.EnumerateArray()
                .Select(l => (Id: l.GetProperty("id").GetString()!, Name: l.TryGetProperty("name", out var n) ? n.GetString()! : "Custom Pad"))
                .ToList();
            foreach (var layout in PhoneLayout.All.Where(l => layouts.All(x => x.Id != l.Id)))
            {
                using var content = new StringContent(layout.ToJson(), Encoding.UTF8, "application/json");
                using var reply = await http.PostAsync(url, content, ct);
                HubLog.Info($"PadForge: Vorlage „{layout.Name}“ angelegt → {(int)reply.StatusCode}");
                if (reply.IsSuccessStatusCode)
                    layouts.Add((layout.Id, layout.Name));
            }
            return layouts;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or KeyNotFoundException
                                   || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            HubLog.Warn("Handy-Vorlagen konnten nicht gelesen oder angelegt werden", ex);
            return null;
        }
    }

    /// <summary>Beendet PadForge über seine Pipe (es läuft als Administrator und lässt sich sonst nicht schließen).</summary>
    public async Task<bool> ExitAsync(CancellationToken ct = default)
    {
        if (!IsRunning)
            return true;
        await SendAsync("exit", ct);
        for (var i = 0; i < 40 && IsRunning; i++)
            await Task.Delay(250, ct);
        return !IsRunning;
    }

    /// <summary>Startet PadForge im Hintergrund (Windows fragt per UAC nach Administratorrechten).</summary>
    public async Task<bool> EnsureRunningAsync(CancellationToken ct = default, bool? webController = null)
    {
        await _start.WaitAsync(ct);
        try
        {
            return await StartAsync(ct, webController);
        }
        finally
        {
            _start.Release();
        }
    }

    private async Task<bool> StartAsync(CancellationToken ct, bool? webController)
    {
        var exe = ExePath;
        if (exe == null)
            return false;
        if (!IsRunning)
        {
            ConfigureForHub(webController);
            try
            {
                // Nicht auf dem Oberflächen-Thread: der Aufruf kehrt erst nach der Admin-Abfrage zurück
                await Task.Run(() => Process.Start(new ProcessStartInfo(exe)
                {
                    WorkingDirectory = Folder,
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Minimized,
                }), ct);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                HubLog.Warn("PadForge-Start abgelehnt (UAC?)", ex);
                return false;
            }
        }
        // Auf die Pipe warten
        for (int i = 0; i < 40 && !ct.IsCancellationRequested; i++)
        {
            if (await SendAsync("query", ct) != null)
            {
                File.WriteAllText(FirstRunMarker, DateTimeOffset.Now.ToString("o"));
                return true;
            }
            await Task.Delay(500, ct);
        }
        return false;
    }

    /// <summary>Aktiviert ein PadForge-Profil. Antwort z. B. „ok &lt;Profil&gt;“ oder „error unknown-profile“.</summary>
    public Task<string?> ActivateAsync(string profile, CancellationToken ct = default) =>
        SendAsync("activate " + profile, ct);

    public Task<string?> DeactivateAsync(CancellationToken ct = default) => SendAsync("deactivate", ct);

    public async Task<string?> SendAsync(string command, CancellationToken ct = default)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(1500);
            await pipe.ConnectAsync(timeout.Token);
            var bytes = Encoding.UTF8.GetBytes(command + "\n");
            await pipe.WriteAsync(bytes, timeout.Token);
            await pipe.FlushAsync(timeout.Token);
            var sb = new StringBuilder();
            var buffer = new byte[256];
            while (sb.Length < 1024)
            {
                var n = await pipe.ReadAsync(buffer, timeout.Token);
                if (n <= 0)
                    break;
                sb.Append(Encoding.UTF8.GetString(buffer, 0, n));
                if (sb.ToString().Contains('\n'))
                    break;
            }
            var response = sb.ToString().Trim();
            HubLog.Info($"PadForge: {command} → {response}");
            return response;
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Fenster zeigen (Advanced): startet PadForge, falls nötig, und holt es über die Pipe nach vorne. Ein laufendes wird nie
    /// ein zweites Mal gestartet (das meldet nur „läuft bereits“).
    /// </summary>
    /// <returns>false, wenn kein Fenster nach vorne geholt werden konnte.</returns>
    public async Task<bool> ShowAsync(bool webController)
    {
        if ((!IsRunning || _start.CurrentCount == 0) && !await EnsureRunningAsync(webController: webController))
            return false;
        return (await SendAsync("show"))?.StartsWith("ok", StringComparison.Ordinal) == true;
    }
}
