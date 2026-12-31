using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;
using EmulatorPCHub.App.Controls;
using EmulatorPCHub.App.Services;
using EmulatorPCHub.Controllers;
using EmulatorPCHub.UI.Services;

namespace EmulatorPCHub.App.Views;

/// <summary>Abschnitt „Handy als Controller“ der Controller-Seite: einschalten, QR-Code, Schritte.</summary>
public sealed partial class ControllersPage
{
    private static PhoneControllerService Phone => App.Hub.Input.Phone;

    private DateTime _phoneChecked;

    /// <summary>Alle paar Sekunden nachsehen, ob der Web Controller noch antwortet; der nächste Takt zeigt die Änderung.</summary>
    private async void RefreshPhone()
    {
        if (!Phone.Enabled || DateTime.UtcNow - _phoneChecked < TimeSpan.FromSeconds(5))
            return;
        _phoneChecked = DateTime.UtcNow;
        try
        {
            await Phone.RefreshAsync();
        }
        catch (Exception ex)
        {
            Core.Logging.HubLog.Warn("Handy-Controller: Prüfen fehlgeschlagen", ex);
        }
    }

    private void BuildPhone()
    {
        Body.Children.Add(Section("Handy als Controller",
            "Android und iPhone ohne App: Das Handy zeigt im Browser ein Gamepad, am PC ist es ein weiterer Controller."));

        var installed = App.Hub.Input.PadForge.Status().Installed;
        var items = new List<UIElement>
        {
            Ui.Toggle("Handy als Controller", Phone.Enabled, on => _ = SetPhoneAsync(on)),
        };

        if (!installed)
        {
            items.Add(Ui.Status("Dafür braucht der Hub PadForge (Komponenten → PadForge).", false));
            items.Add(Ui.Buttons(Ui.Action("Zu Komponenten", "", () => MainWindow.Current.Navigate(typeof(DownloadsPage)))));
        }
        else if (Phone.Enabled)
        {
            if (Phone.Status == PhoneStatus.Ready && Phone.Url is { } url)
                items.Add(PhoneConnect(url));
            else if (Phone.Status == PhoneStatus.Starting)
                items.Add(Ui.Status("PadForge wird gestartet …", true));
            else
            {
                items.Add(Ui.Status(PhoneProblem(), false));
                items.Add(Ui.Buttons(Ui.AsyncAction("Jetzt starten", "", () => SetPhoneAsync(true), primary: true)));
            }
            items.Add(Ui.Buttons(Ui.AsyncAction("PadForge öffnen (Advanced)", "", ShowPadForgeAsync)));
        }

        items.Add(Ui.Subtle("Nur im eigenen Heimnetz verwenden. Vibration geht auf Android, nicht auf dem iPhone. " +
                            "Touchscreen und Bewegungssteuerung der Konsolen übernimmt das Handy nicht."));
        Body.Children.Add(Roomy(Ui.Card([.. items])));
    }

    private static string PhoneProblem() => Phone.Status switch
    {
        PhoneStatus.NoServer => "PadForge läuft, aber der Web Controller antwortet nicht. In PadForge unter Extras → Web-Controller einschalten.",
        PhoneStatus.NeedsRestart => "PadForge muss neu starten: bitte im Infobereich beenden und dann „Jetzt starten“ wählen.",
        PhoneStatus.NoNetwork => "Kein Netzwerk gefunden – PC und Handy müssen im selben WLAN/LAN sein.",
        _ => "PadForge läuft noch nicht. Beim Start fragt Windows nach Admin-Rechten.",
    };

    /// <summary>QR-Code und die Schritte am Handy.</summary>
    private UIElement PhoneConnect(string url)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        var bitmap = new BitmapImage();
        bitmap.SetSource(new MemoryStream(new PngByteQRCode(data).GetGraphic(10)).AsRandomAccessStream());

        var steps = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var chosen = App.Hub.Input.Profiles.PhoneLayoutId;
        steps.Children.Add(Ui.Dropdown("QR-Code öffnet",
            [.. Phone.Layouts.Select(l => (l.Id, l.Name)), (PhoneLayout.MotionChoice, Core.Loc.T("Switch Pro mit Motion-Knopf")),
                ("", Core.Loc.T("Startseite (alle Vorlagen)"))],
            chosen == PhoneLayout.MotionChoice || Phone.Layouts.Any(l => l.Id == chosen) ? chosen : "",
            id => _ = SelectPhoneLayoutAsync(id)));
        steps.Children.Add(Ui.Text("1. Handy ins selbe WLAN bringen und den Code mit der Kamera scannen.", 15));
        steps.Children.Add(Ui.Text("2. Die Zertifikatswarnung im Browser einmal bestätigen.", 15));
        steps.Children.Add(Ui.Text("3. Jede Vorlage einmal in PadForge zuweisen: „Xbox #1“ → „Gerät hinzufügen“ → Name der Vorlage (ohne Xbox-Controller: „Geräte“ → „Verwenden“ → „Xbox“).", 15));
        steps.Children.Add(Ui.Text(url, 17, bold: true));
        steps.Children.Add(Ui.Subtle("Tasten anders anordnen: am Handy auf das Stift-Symbol tippen, verschieben und speichern."));
        steps.Children.Add(Ui.Subtle("Bewegungsspiele (Switch, Wii): „Switch Pro mit Motion-Knopf“ wählen, am Handy unten rechts auf „Motion“ tippen und erlauben."));
        steps.Children.Add(Ui.Subtle("Eigene Vorlage: auf der Startseite am Handy „More Layouts“ → „Build Your Own“. Sie ist für alle Handys an diesem PC da und steht hier in der Auswahl."));
        steps.Children.Add(Ui.Subtle("Lädt die Seite nicht: prüfen, ob die Windows-Firewall PadForge erlaubt."));

        var row = new Grid { ColumnSpacing = 24, Margin = new Thickness(0, 8, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new Image { Source = bitmap, Width = 220, Height = 220, VerticalAlignment = VerticalAlignment.Top });
        Grid.SetColumn(steps, 1);
        row.Children.Add(steps);
        return row;
    }

    private async Task SelectPhoneLayoutAsync(string id)
    {
        App.Hub.Input.Profiles.PhoneLayoutId = id;
        await Phone.RefreshAsync();
        Build(keepFocus: true);
    }

    private async Task SetPhoneAsync(bool on)
    {
        try
        {
            if (!on)
            {
                var disable = Phone.DisableAsync();
                Build(keepFocus: true);
                if (!await disable)
                    await Dialogs.MessageAsync("Handy als Controller",
                        "PadForge ließ sich nicht beenden – bitte im Infobereich schließen, sonst bleibt der Server im Netz offen.");
            }
            else
            {
                var status = App.Hub.Input.PadForge.Status();
                if (status.Installed && !status.FirstRunDone && !await ConfirmFirstRunAsync())
                {
                    Build(keepFocus: true);
                    return;
                }
                var enable = Phone.EnableAsync();
                Build(keepFocus: true);
                await enable;
            }
        }
        catch (Exception ex)
        {
            Core.Logging.HubLog.Warn("Handy-Controller konnte nicht umgeschaltet werden", ex);
            await Dialogs.MessageAsync("Handy als Controller", "Das hat nicht geklappt. Details unter Einstellungen → Logs.");
        }
        Build(keepFocus: true);
    }

    private static Task<bool> ConfirmFirstRunAsync() => Dialogs.ConfirmAsync("PadForge einrichten",
        "PadForge läuft immer mit Administratorrechten – Windows fragt gleich einmal nach (UAC).\n\n" +
        "Beim ersten Start installiert PadForge den Treiber HIDMaestro für virtuelle Controller. Danach startet der Hub " +
        "PadForge bei Bedarf automatisch im Hintergrund und schaltet die Profile selbst um.\n\nJetzt starten?", "Starten");
}
