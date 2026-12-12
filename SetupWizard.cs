using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FritzNetMonitor;

/// <summary>Installations-Assistent (FritzNetMonitor.exe --setup): Installieren für den aktuellen Benutzer oder portabel entpacken.
/// Mit --dry werden nur die Schritte angezeigt, es wird nichts verändert.</summary>
public static class SetupWizard
{
    const string ExeName = "FritzNetMonitor.exe";
    const string UninstKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FritzNetMonitor";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    class Opts
    {
        public bool Portable, StartMenu = true, Desktop, Autostart, Upgrade;
        public string Folder = "";
    }

    static string DefaultInstall => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FritzNetMonitor");
    static string DefaultPortable => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FritzNetMonitor-Portabel");
    static string DesktopLnk => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "FritzNetMonitor.lnk");
    static string StartLnk => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "FritzNetMonitor.lnk");

    /// <summary>Leises Update (--setup --silent): ersetzt die installierte Version ohne Assistent und startet sie neu. Verknüpfungen und Autostart bleiben, wie sie sind.</summary>
    public static void RunSilent()
    {
        string installed = Path.Combine(DefaultInstall, ExeName);
        if (!File.Exists(installed)) { MessageBox.Show("Das leise Update ist nur für eine installierte Version möglich. Bitte das Setup (FritzNetMonitor-Setup.exe) verwenden.", "FritzNetMonitor Update", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        var o = new Opts { Upgrade = true, Folder = DefaultInstall, StartMenu = true, Desktop = File.Exists(DesktopLnk) };
        using (var rk = Registry.CurrentUser.OpenSubKey(RunKey)) o.Autostart = rk?.GetValue("FritzNetMonitor") != null;
        var err = Install(o, new List<string>(), false, out var exe);
        if (err != null) { MessageBox.Show(err, "FritzNetMonitor Update", MessageBoxButton.OK, MessageBoxImage.Error); return; }
        try { Process.Start(new ProcessStartInfo(exe!) { WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = false }); } catch { }
    }

    /// <summary>Zeigt den Assistenten; Rückgabe = Pfad der zu startenden EXE oder null.</summary>
    public static void Run(bool dry, bool fresh = false)
    {
        string ver = Updater.Current.ToString(3);
        string installed = Path.Combine(DefaultInstall, ExeName);
        string oldVer = "";
        if (File.Exists(installed) && !fresh)
        {
            try { oldVer = (FileVersionInfo.GetVersionInfo(installed).ProductVersion ?? "").Split('+')[0]; } catch { }
            if (oldVer.Length == 0) oldVer = "unbekannt";
        }
        var o = new Opts { Folder = DefaultInstall, Upgrade = oldVer.Length > 0 };
        if (o.Upgrade)
        {
            o.Desktop = File.Exists(DesktopLnk);
            using var rk = Registry.CurrentUser.OpenSubKey(RunKey); o.Autostart = rk?.GetValue("FritzNetMonitor") != null;
        }

        // ---- Seite: Willkommen ----
        var w1 = Wiz.Page();
        w1.Children.Add(Wiz.Text(o.Upgrade
            ? $"Auf diesem PC ist FritzNetMonitor {oldVer} installiert. Der Assistent aktualisiert es auf Version {ver}. Einstellungen, Namen, Verlauf und gespeicherte Kennwörter bleiben erhalten."
            : $"Dieser Assistent installiert FritzNetMonitor {ver} – die Netzwerkübersicht für Ihre FRITZ!Box – und führt Sie danach durch die Grundeinstellungen."));
        w1.Children.Add(Wiz.Card(Bullets(
            "Keine Administratorrechte nötig – die Installation gilt nur für Ihr Benutzerkonto.",
            "Ihre Daten bleiben auf diesem PC. Die App kommuniziert nur mit Ihrer FRITZ!Box im lokalen Netz.",
            "Vorbereitung: Sie brauchen die Adresse der FRITZ!Box (meist fritz.box) und einen Benutzer mit Kennwort.")));
        if (dry) w1.Children.Add(Wiz.Text("Testlauf (--dry): Es wird nichts installiert oder verändert.", bold: true));

        // ---- Seite: Art & Ordner ----
        var rInst = Wiz.Radio("Installieren (empfohlen)", "Startmenü-Eintrag, Deinstallation über Windows-Einstellungen, Update-Prüfung. Programm unter %LocalAppData%\\Programs.", "art", true);
        var rPort = Wiz.Radio("Portabel (z. B. USB-Stick)", "Nur ein Ordner, keine Einträge in Windows. Einstellungen und Verlauf liegen im Unterordner „Daten“ daneben; Kennwörter nur mit Master-Kennwort.", "art", false);
        var folder = Wiz.Field(o.Folder);
        var browse = Dlg.Btn("Durchsuchen …"); browse.Margin = new Thickness(8, 0, 0, 10);
        browse.Click += (_, _) =>
        {
            var d = new OpenFolderDialog { Title = "Zielordner wählen" };
            if (d.ShowDialog() == true) folder.Text = d.FolderName;
        };
        rInst.Checked += (_, _) => { if (folder.Text == DefaultPortable) folder.Text = DefaultInstall; };
        rPort.Checked += (_, _) => { if (folder.Text == DefaultInstall) folder.Text = DefaultPortable; };
        var w2 = Wiz.Page();
        w2.Children.Add(rInst); w2.Children.Add(rPort);
        w2.Children.Add(Wiz.Text("Zielordner", muted: true, size: 12, margin: new Thickness(0, 14, 0, 3)));
        var fr = new DockPanel(); DockPanel.SetDock(browse, Dock.Right); fr.Children.Add(browse); fr.Children.Add(folder);
        w2.Children.Add(fr);

        // ---- Seite: Optionen ----
        var cStart = Wiz.Check("Verknüpfung im Startmenü", true);
        var cDesk = Wiz.Check("Verknüpfung auf dem Desktop", o.Desktop);
        var cAuto = Wiz.Check("Mit Windows starten (im Infobereich, ohne Fenster)", o.Autostart);
        var w3 = Wiz.Page();
        w3.Children.Add(Wiz.Card(new StackPanel { Children = { cStart, cDesk, cAuto } }));
        w3.Children.Add(Wiz.Text("Der Autostart lässt die Überwachung im Hintergrund laufen und meldet z. B. getrennte Internetverbindungen oder neue Geräte. Sie können das später unter Einstellungen ändern.", muted: true, size: 12));

        // ---- Seite: Zusammenfassung ----
        var sum = Wiz.Text("");
        var w4 = Wiz.Page(); w4.Children.Add(Wiz.Card(sum));

        void Collect()
        {
            if (!o.Upgrade) { o.Portable = rPort.IsChecked == true; o.Folder = folder.Text.Trim(); }
            else o.Folder = DefaultInstall;
            o.StartMenu = o.Upgrade || cStart.IsChecked == true; o.Desktop = cDesk.IsChecked == true; o.Autostart = cAuto.IsChecked == true;
        }

        string? startExe = null; bool startNow = true;
        var pages = new List<WizardPage>
        {
            new() { Title = o.Upgrade ? "FritzNetMonitor aktualisieren" : "Willkommen bei FritzNetMonitor", Subtitle = "Netzwerkübersicht für die FRITZ!Box", Body = w1 },
            new() { Title = "Wie soll installiert werden?", Subtitle = "Normale Installation oder portable Version", Body = w2, Skip = () => o.Upgrade,
                    Leave = () => { Collect(); return Task.FromResult<string?>(o.Folder.Length < 4 ? "Bitte einen gültigen Zielordner angeben." : null); } },
            new() { Title = "Verknüpfungen und Autostart", Subtitle = "Was soll zusätzlich eingerichtet werden?", Body = w3, Skip = () => o.Upgrade || rPort.IsChecked == true },
            new() { Title = o.Upgrade ? "Bereit zum Aktualisieren" : "Bereit zur Installation", Subtitle = "Bitte prüfen Sie die Auswahl.", Body = w4,
                    Enter = () => { Collect(); sum.Text = Summary(o, ver); } }
        };

        var win = new WizardWindow(null, "FritzNetMonitor Setup", pages, "Abbrechen", 700, 560) { FinishText = o.Upgrade ? "Aktualisieren" : "Installieren" };
        win.OnFinish = async () =>
        {
            Collect();
            var log = new List<string>();
            var err = await Task.Run(() => Install(o, log, dry, out startExe));
            if (err != null) return err + "\n\nSie können es erneut versuchen.";
            var done = Wiz.Page();
            done.Children.Add(Wiz.Card(Wiz.Text(string.Join("\n", log.Select(l => "✓ " + l)), margin: new Thickness(0))));
            var cRun = Wiz.Check("FritzNetMonitor jetzt starten", true);
            cRun.Checked += (_, _) => startNow = true; cRun.Unchecked += (_, _) => startNow = false;
            done.Children.Add(cRun);
            done.Children.Add(Wiz.Text(o.Portable
                ? "Beim ersten Start führt Sie der Einrichtungsassistent durch die Verbindung zur FRITZ!Box und die Grundeinstellungen. Die portable Version legt ihre Daten im Ordner „Daten“ neben der EXE ab."
                : "Beim ersten Start führt Sie der Einrichtungsassistent durch die Verbindung zur FRITZ!Box und die Grundeinstellungen.", muted: true, size: 12));
            win.ShowDone(dry ? "Testlauf abgeschlossen" : (o.Upgrade ? "Aktualisierung abgeschlossen" : "Installation abgeschlossen"), "FritzNetMonitor " + ver, done, "Fertig");
            return null;
        };
        win.ShowDialog();
        if (startExe != null && startNow && !dry)
            try { Process.Start(new ProcessStartInfo(startExe) { WorkingDirectory = Path.GetDirectoryName(startExe)!, UseShellExecute = false }); } catch { }
    }

    static UIElement Bullets(params string[] items)
    {
        var p = new StackPanel();
        foreach (var t in items) p.Children.Add(Wiz.Text("•  " + t, margin: new Thickness(0, 2, 0, 6), size: 13));
        return p;
    }

    static string Summary(Opts o, string ver)
    {
        var l = new List<string>();
        if (o.Upgrade) l.Add($"Aktualisieren auf Version {ver} in:\n{o.Folder}\n\nEinstellungen und Daten bleiben unverändert.");
        else if (o.Portable) l.Add($"Portable Version {ver} entpacken nach:\n{o.Folder}\n\nDaten liegen im Unterordner „Daten“. Es werden keine Windows-Einträge angelegt.");
        else
        {
            l.Add($"Installieren von Version {ver} nach:\n{o.Folder}\n");
            l.Add("• Startmenü-Verknüpfung" + (o.StartMenu ? "" : " – nein"));
            l.Add("• Desktop-Verknüpfung" + (o.Desktop ? "" : " – nein"));
            l.Add("• Autostart im Infobereich" + (o.Autostart ? "" : " – nein"));
            l.Add("• Eintrag in Windows-Einstellungen → Apps (Deinstallation)");
        }
        return string.Join("\n", l);
    }

    // ---------------- Installation ----------------
    static string? Install(Opts o, List<string> log, bool dry, out string? exeToStart)
    {
        exeToStart = null;
        try
        {
            string self = Environment.ProcessPath!;
            string srcDir = Path.GetDirectoryName(self)!;
            string target = o.Folder;
            string dst = Path.Combine(target, ExeName);

            foreach (var p in Process.GetProcessesByName("FritzNetMonitor"))
            {
                if (p.Id == Environment.ProcessId) continue;
                if (!dry) { try { p.Kill(); p.WaitForExit(5000); } catch { } }
                log.Add("Laufende Instanz beendet");
            }

            if (!dry) Directory.CreateDirectory(target);
            if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
            {
                if (!dry) CopyRetry(self, dst);
                log.Add("Programmdatei kopiert");
            }

            if (o.Portable)
            {
                if (!dry) File.WriteAllText(Path.Combine(target, "portable.txt"), "Portabler Modus: Diese Datei neben FritzNetMonitor.exe lassen. Einstellungen und Verlauf liegen dann im Ordner 'Daten' daneben.");
                log.Add("Portabler Modus eingerichtet (Datei portable.txt, Daten im Ordner „Daten“)");
                exeToStart = dst; return null;
            }

            foreach (var f in new[] { "Uninstall.ps1", "app.ico" })
            {
                var s = Path.Combine(srcDir, f);
                if (File.Exists(s) && !string.Equals(Path.GetFullPath(s), Path.GetFullPath(Path.Combine(target, f)), StringComparison.OrdinalIgnoreCase))
                    if (!dry) File.Copy(s, Path.Combine(target, f), true);
            }
            string ico = Path.Combine(target, "app.ico");

            if (o.StartMenu) { if (!dry) Shortcut(StartLnk, dst, target, ico); log.Add("Startmenü-Verknüpfung angelegt"); }
            if (o.Desktop) { if (!dry) Shortcut(DesktopLnk, dst, target, ico); log.Add("Desktop-Verknüpfung angelegt"); }
            else if (o.Upgrade && File.Exists(DesktopLnk) && !dry) File.Delete(DesktopLnk);

            if (!dry)
            {
                using var rk = Registry.CurrentUser.CreateSubKey(RunKey);
                if (o.Autostart) rk.SetValue("FritzNetMonitor", "\"" + dst + "\" --tray"); else rk.DeleteValue("FritzNetMonitor", false);
                string ver = (FileVersionInfo.GetVersionInfo(self).ProductVersion ?? "").Split('+')[0];
                using var k = Registry.CurrentUser.CreateSubKey(UninstKey);
                k.SetValue("DisplayName", "FritzNetMonitor");
                k.SetValue("DisplayVersion", ver);
                k.SetValue("Publisher", "FritzNetMonitor");
                k.SetValue("InstallLocation", target);
                k.SetValue("DisplayIcon", ico);
                k.SetValue("UninstallString", "powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"" + Path.Combine(target, "Uninstall.ps1") + "\"");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            log.Add(o.Autostart ? "Autostart im Infobereich aktiviert" : "Autostart aus");
            log.Add("Eintrag unter Windows-Einstellungen → Apps angelegt");
            exeToStart = dst;
            return null;
        }
        catch (Exception ex) { return "Die Installation ist fehlgeschlagen: " + ex.Message; }
    }

    static void CopyRetry(string from, string to)
    {
        for (int i = 0; ; i++)
        {
            try { File.Copy(from, to, true); return; }
            catch (IOException) when (i < 8) { System.Threading.Thread.Sleep(400); }
        }
    }

    static void Shortcut(string lnk, string target, string workDir, string icon)
    {
        var t = Type.GetTypeFromProgID("WScript.Shell")!;
        dynamic sh = Activator.CreateInstance(t)!;
        dynamic l = sh.CreateShortcut(lnk);
        l.TargetPath = target; l.WorkingDirectory = workDir; l.Description = "FRITZ!Box Netzwerkübersicht";
        if (File.Exists(icon)) l.IconLocation = icon;
        l.Save();
    }
}
