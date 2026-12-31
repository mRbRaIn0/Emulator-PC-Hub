using System.Diagnostics;
using System.Text.RegularExpressions;
using EmulatorPCHub.Core.Backup;
using EmulatorPCHub.Core.Logging;
using EmulatorPCHub.Core.Models;
using EmulatorPCHub.Emulation.Switch;
using EmulatorPCHub.Library;

namespace EmulatorPCHub.Mods;

public sealed record CtgpStatus(bool Installed, bool Enabled, string? Version, string? Path, long SizeBytes);

public sealed record Mk8AddOnStatus(
    int DlcFilesFound,
    int DlcRegistered,
    string? UpdateFile,
    string? UpdateVersionText,
    bool UpdateMatchesCtgp);

/// <summary>
/// Mario Kart 8 Deluxe + CTGP Deluxe (Plan Abschnitt 8) sowie eigene Updates/DLCs (Booster-Streckenpass).
/// CTGP Deluxe wirkt wie eine eigene Edition: Aktivieren/Deaktivieren ohne manuelles Verschieben.
/// </summary>
public sealed partial class MarioKart8DeluxeService
{
    public const string TitleId = KnownGames.MarioKart8DeluxeTitleId;
    public const string CtgpFolderName = "CTGP-DX";
    /// <summary>CTGP Deluxe 1.1.x setzt Spielversion 3.0.3 voraus.</summary>
    public const string CtgpRequiredGameVersion = "3.0.3";

    /// <summary>Spielerzahl je Spielversion: ab 4.0.0 bis zu 8, davor (auch CTGP Deluxe mit 3.0.3) bis zu 4.</summary>
    public static string PlayersForVersion(string? version) =>
        System.Version.TryParse(version, out var v) && v >= new System.Version(4, 0, 0) ? "1-8" : "1-4";

    private readonly SwitchModManager _mods;
    private readonly Func<SwitchEmulatorAdapter> _adapter;
    private readonly LibraryService _library;
    private readonly BackupService? _backups;

    public MarioKart8DeluxeService(SwitchModManager mods, Func<SwitchEmulatorAdapter> adapter, LibraryService library,
        BackupService? backups = null)
    {
        _mods = mods;
        _adapter = adapter;
        _library = library;
        _backups = backups;
    }

    public ModInfo? FindCtgp() =>
        _mods.List(TitleId).FirstOrDefault(m => m.Name.Contains("CTGP", StringComparison.OrdinalIgnoreCase));

    public CtgpStatus CtgpStatus()
    {
        var mod = FindCtgp();
        return mod == null
            ? new CtgpStatus(false, false, null, null, 0)
            : new CtgpStatus(true, mod.Enabled, mod.Version, mod.Path, 0);
    }

    /// <summary>Aktiviert Mods und Spielversion passend zum Preset (Vanilla = keine Mods, CTGP = nur CTGP, Custom = Auswahl).</summary>
    public async Task ApplyPresetAsync(GamePreset preset, IReadOnlyCollection<string> customMods, IProgress<string>? progress = null,
        string? customVersion = null)
    {
        ApplyVersion(preset.Kind, customVersion);
        IReadOnlyCollection<string> wanted = preset.Kind switch
        {
            PresetKind.CtgpDeluxe => FindCtgp() is { } c ? [c.Name]
                : throw new Emulation.LaunchException("CTGP Deluxe ist nicht installiert (Mods → CTGP Deluxe importieren)."),
            PresetKind.Custom => customMods,
            _ => preset.Mods,
        };
        await _mods.ActivateExactlyAsync(TitleId, wanted, progress);
        HubLog.Info($"MK8DX-Preset {preset.Name}: aktive Mods = {string.Join(", ", wanted)}");
    }

    public IReadOnlyList<GameFileInfo> DlcFiles() =>
        _library.SwitchAddOns.TryGetValue(TitleId, out var a) ? a.Dlcs : [];

    public IReadOnlyList<GameFileInfo> UpdateFiles() =>
        _library.SwitchAddOns.TryGetValue(TitleId, out var a) ? a.Updates : [];

    [GeneratedRegex(@"(?<!\d)(\d+\.\d+\.\d+)(?!\d)")]
    private static partial Regex DisplayVersion();

    public static string? VersionText(GameFileInfo? update)
    {
        if (update == null)
            return null;
        var m = DisplayVersion().Match(Path.GetFileName(update.Path));
        if (m.Success)
            return m.Groups[1].Value;
        return update.Version is { } v ? $"v{v}" : null;
    }

    public Mk8AddOnStatus AddOnStatus()
    {
        var dlcs = DlcFiles();
        var update = UpdateFiles().OrderBy(u => u.Version ?? 0).LastOrDefault();
        var registered = 0;
        try
        {
            registered = _adapter().RegisteredDlcPaths(TitleId).Count;
        }
        catch (Exception)
        {
        }
        var versionText = VersionText(update);
        return new Mk8AddOnStatus(dlcs.Count, registered, update?.Path, versionText, versionText == CtgpRequiredGameVersion);
    }

    /// <summary>Update-Datei, mit der eine Edition startet: CTGP 3.0.3, Custom die gewählte, sonst die neueste.</summary>
    public GameFileInfo? UpdateFor(PresetKind kind, string? customVersion)
    {
        var updates = UpdateFiles().Where(u => u.Version != null).OrderBy(u => u.Version).ToList();
        return kind switch
        {
            PresetKind.CtgpDeluxe => updates.LastOrDefault(u => VersionText(u) == CtgpRequiredGameVersion),
            PresetKind.Custom => updates.LastOrDefault(u => VersionText(u) == customVersion) ?? updates.LastOrDefault(),
            _ => updates.LastOrDefault(),
        };
    }

    private void ApplyVersion(PresetKind kind, string? customVersion)
    {
        var update = UpdateFor(kind, customVersion);
        if (update?.Version is not { } version)
        {
            if (kind == PresetKind.CtgpDeluxe)
                throw new Emulation.LaunchException("CTGP Deluxe braucht das Update 3.0.3 (eigene Datei in den Switch-Updates-Ordner legen).");
            return; // keine Updates vorhanden
        }
        var all = UpdateFiles().Where(u => u.Version != null).OrderBy(u => u.Version).ToList();
        RegisterAddOns();
        UseSaveOf(VersionText(update)!, VersionText(all[^1])!);
        _adapter().SelectUpdateVersion(TitleId, version, all.Select(u => u.Version!.Value).Distinct().ToList());
        HubLog.Info($"MK8DX startet mit Update {VersionText(update)}");
    }

    /// <summary>
    /// Jede Spielversion behält ihren eigenen Spielstand (ein älteres Spiel liest neuere Stände nicht sicher).
    /// Der Stand der bisherigen Version wird weggelegt und der der neuen eingesetzt; beim ersten Mal startet sie mit einer Kopie.
    /// </summary>
    private void UseSaveOf(string version, string versionBeforeHubManagedIt)
    {
        var data = _adapter().DataDirectory();
        var store = Path.Combine(data, "hub", "mk8dx-saves");
        var marker = Path.Combine(store, "active.txt");
        var active = File.Exists(marker) ? File.ReadAllText(marker).Trim() : versionBeforeHubManagedIt;
        if (active == version)
            return;
        if (Process.GetProcessesByName("eden").Length > 0)
            throw new Emulation.LaunchException("Eden läuft noch – bitte zuerst beenden, damit der Spielstand sicher gewechselt wird.");

        var root = Path.Combine(data, "nand", "user", "save", "0000000000000000");
        var users = Directory.Exists(root) ? Directory.GetDirectories(root) : [];
        foreach (var user in users)
        {
            var live = Path.Combine(user, TitleId);
            if (!Directory.Exists(live))
                continue;
            _backups?.BackupDirectory(BackupCategory.Saves, live, $"mk8dx-{active}");
            ReplaceDirectory(live, Path.Combine(store, active, Path.GetFileName(user)));
        }
        var slot = Path.Combine(store, version);
        if (Directory.Exists(slot))
            foreach (var saved in Directory.GetDirectories(slot).Where(d => !d.EndsWith(".new", StringComparison.Ordinal)))
                ReplaceDirectory(saved, Path.Combine(root, Path.GetFileName(saved), TitleId));
        Directory.CreateDirectory(store);
        File.WriteAllText(marker, version);
        HubLog.Info($"MK8DX-Spielstand gewechselt: {active} → {version}");
    }

    /// <summary>Erst vollständig neben das Ziel kopieren, dann austauschen – bei einem Fehler bleibt das Ziel erhalten.</summary>
    private static void ReplaceDirectory(string source, string target)
    {
        var temp = target + ".new";
        if (Directory.Exists(temp))
            Directory.Delete(temp, recursive: true);
        Directory.CreateDirectory(temp);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(temp, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
        if (Directory.Exists(target))
            Directory.Delete(target, recursive: true);
        Directory.Move(temp, target);
    }

    /// <summary>Trägt alle gefundenen eigenen Updates und DLCs im Switch-Emulator ein.</summary>
    public int RegisterAddOns() =>
        _library.SwitchAddOns.TryGetValue(TitleId, out var a)
            ? SwitchAddOnRegistration.Register(_adapter(), TitleId, a, _library.ResolveNas)
            : SwitchAddOnRegistration.Register(_adapter(), TitleId, new SwitchAddOns());
}
