using EmulatorPCHub.Controllers;
using EmulatorPCHub.Core.Logging;
using EmulatorPCHub.Core.Net;

namespace EmulatorPCHub.UI.Services;

public enum PhoneStatus
{
    Off,
    NotInstalled,
    Starting,
    /// <summary>Der Web Controller antwortet; <see cref="PhoneControllerService.Url"/> ist die Adresse fürs Handy.</summary>
    Ready,
    /// <summary>PadForge läuft nicht.</summary>
    NotRunning,
    /// <summary>PadForge läuft, der Web Controller antwortet aber nicht.</summary>
    NoServer,
    /// <summary>PadForge muss für die Änderung neu starten, ließ sich aber nicht beenden.</summary>
    NeedsRestart,
    /// <summary>Der PC ist in keinem Netzwerk.</summary>
    NoNetwork,
}

/// <summary>
/// „Handy als Controller“: Der Web Controller von PadForge liefert im Heimnetz eine Seite, die das Handy im Browser zum
/// Gamepad macht; am PC erscheint ein virtueller Controller. Der Hub schaltet ihn ein, startet PadForge und zeigt die Adresse.
/// </summary>
public sealed class PhoneControllerService(PadForgeService padForge, ControllerProfileStore profiles)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PhoneStatus Status { get; private set; } = profiles.PhoneController ? PhoneStatus.NotRunning : PhoneStatus.Off;

    /// <summary>Adresse für das Handy, z. B. <c>https://192.168.1.20:8080/</c>. Nur bei <see cref="PhoneStatus.Ready"/>.</summary>
    public string? Url { get; private set; }

    public bool Enabled => profiles.PhoneController;

    /// <summary>Vorlagen im Web Controller: die des Hubs und selbst gebaute. Gefüllt bei <see cref="PhoneStatus.Ready"/>.</summary>
    public IReadOnlyList<(string Id, string Name)> Layouts { get; private set; } = [];

    public static string BuildUrl(string scheme, string address, int port) => $"{scheme}://{address}:{port}/";

    /// <summary>
    /// Beim Hub-Start wird PadForge nicht gestartet (keine Admin-Abfrage): Läuft es nicht mehr, steht der Schalter wieder auf aus.
    /// </summary>
    public void ResetAtStartup()
    {
        if (!profiles.PhoneController || padForge.IsRunning)
            return;
        profiles.PhoneController = false;
        Set(PhoneStatus.Off);
    }

    public async Task<PhoneStatus> EnableAsync(CancellationToken ct = default)
    {
        profiles.PhoneController = true;
        await _gate.WaitAsync(ct);
        try
        {
            if (padForge.ExePath == null)
                return Set(PhoneStatus.NotInstalled);
            Set(PhoneStatus.Starting);

            // Den Motion-Server liest PadForge nur beim Start
            if (padForge.IsRunning && !padForge.MotionServerConfigured && !await padForge.ExitAsync(ct))
                return Set(PhoneStatus.NeedsRestart);
            var scheme = padForge.IsRunning ? await PadForgeService.ProbeWebControllerAsync(padForge.WebControllerPort, ct) : null;
            if (scheme == null && padForge.IsRunning)
            {
                // Läuft schon: vielleicht ist nur die Eingabe-Engine aus
                await padForge.SendAsync("engine on", ct);
                scheme = await WaitForServerAsync(4, ct);
                // Web Controller ausgeschaltet: PadForge liest die Einstellung nur beim Start
                if (scheme == null && !padForge.WebControllerConfigured && !await padForge.ExitAsync(ct))
                    return Set(PhoneStatus.NeedsRestart);
            }
            if (scheme == null)
            {
                if (!await padForge.EnsureRunningAsync(ct, webController: true))
                    return Set(padForge.IsRunning ? PhoneStatus.NoServer : PhoneStatus.NotRunning);
                await padForge.SendAsync("engine on", ct);
                scheme = await WaitForServerAsync(20, ct);
            }
            return await PublishAsync(scheme, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <returns>false, wenn PadForge sich nicht beenden ließ und der Server deshalb noch offen ist.</returns>
    public async Task<bool> DisableAsync(CancellationToken ct = default)
    {
        profiles.PhoneController = false;
        await _gate.WaitAsync(ct);
        try
        {
            Set(PhoneStatus.Off);
            if (padForge.ExePath == null)
                return true;
            // Läuft der Web Controller noch (oder ist er eingeschaltet), PadForge beenden – sonst bliebe der Server offen
            if (padForge.IsRunning &&
                (padForge.WebControllerConfigured || await PadForgeService.ProbeWebControllerAsync(padForge.WebControllerPort, ct) != null) &&
                !await padForge.ExitAsync(ct))
                return false;
            padForge.ConfigureForHub(webController: false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Zustand neu prüfen, ohne etwas zu starten.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (!profiles.PhoneController || !await _gate.WaitAsync(0, ct))
            return;
        try
        {
            if (padForge.ExePath == null)
                Set(PhoneStatus.NotInstalled);
            else if (!padForge.IsRunning)
                Set(PhoneStatus.NotRunning);
            else
                await PublishAsync(await PadForgeService.ProbeWebControllerAsync(padForge.WebControllerPort, ct), ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string?> WaitForServerAsync(int seconds, CancellationToken ct)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            var scheme = await PadForgeService.ProbeWebControllerAsync(padForge.WebControllerPort, ct);
            if (scheme != null || DateTime.UtcNow >= until)
                return scheme;
            await Task.Delay(500, ct);
        }
    }

    private async Task<PhoneStatus> PublishAsync(string? scheme, CancellationToken ct)
    {
        if (scheme == null)
            return Set(PhoneStatus.NoServer);
        var address = LanAddress.Find();
        if (address == null)
            return Set(PhoneStatus.NoNetwork);
        var port = padForge.WebControllerPort;
        // Der Code führt direkt zur gewählten Vorlage; gibt es sie nicht (mehr), zur Startseite von PadForge mit allen
        Layouts = await PadForgeService.SyncPhoneLayoutsAsync(scheme, port, ct) ?? [];
        var chosen = profiles.PhoneLayoutId;
        var page = chosen == PhoneLayout.MotionChoice ? PhoneLayout.MotionPage
            : Layouts.Any(l => l.Id == chosen) ? PhoneLayout.PageFor(chosen) : "";
        return Set(PhoneStatus.Ready, BuildUrl(scheme, address, port) + page);
    }

    private PhoneStatus Set(PhoneStatus status, string? url = null)
    {
        Url = url;
        return Status = status;
    }
}
