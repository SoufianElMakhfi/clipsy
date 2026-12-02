using System.Diagnostics;
using System.Media;

namespace Clipsy;

/// <summary>Läuft unsichtbar im Tray: Hotkeys, Status-Logo, Clip-Meldungen, Spielerkennung, Watchdog.</summary>
internal sealed class TrayApp : ApplicationContext
{
    AppSettings settings;
    readonly Recorder? recorder;
    readonly PostCompressor? compressor;
    readonly HotkeyManager hotkeys = new();
    readonly StatusOverlay overlay = new();
    readonly ClipToast toast = new();
    readonly EventWaitHandle showSettings = new(false, EventResetMode.AutoReset, Program.ShowSettingsEvent);
    readonly NotifyIcon tray;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    readonly Dictionary<Color, Icon> icons = new();
    readonly ToolStripMenuItem clipItem = new("Clip speichern");
    readonly ToolStripMenuItem toggleItem = new("Pausieren");
    Form? settingsForm;
    bool saving;
    bool hotkeysPaused;
    CaptureTarget? pendingGame;
    int pendingTicks;
    bool codecHintShown;
    Action? balloonClick;
    readonly Updater updater = new();
    bool updateHintShown;

    public TrayApp()
    {
        settings = AppSettings.Load();
        Autostart.Apply(settings.Autostart);

        var menu = new ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(), BackColor = Color.FromArgb(30, 30, 30), ForeColor = Color.FromArgb(242, 242, 242),
            Font = new Font("Segoe UI", 9.5f), ShowImageMargin = false, Padding = new Padding(4),
        };
        clipItem.Click += (_, _) => SaveClip();
        toggleItem.Click += (_, _) => Toggle();
        menu.Items.Add(clipItem);
        menu.Items.Add(toggleItem);
        menu.Items.Add("📂 Clip-Ordner öffnen", null, (_, _) => OpenFolder());
        menu.Items.Add("⚙ Einstellungen", null, (_, _) => OpenSettings());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Beenden", null, (_, _) => Quit());

        tray = new NotifyIcon { Text = "Clipsy", Visible = true, ContextMenuStrip = menu, Icon = IconFor(Brand.Orange) };
        tray.DoubleClick += (_, _) => OpenSettings();
        tray.BalloonTipClicked += (_, _) => balloonClick?.Invoke();
        tray.BalloonTipClosed += (_, _) => balloonClick = null;

        overlay.SetCorner(settings.OverlayCorner);
        overlay.SetWanted(settings.ShowOverlay);

        var ff = FfmpegLocator.Find();
        if (ff is null)
        {
            Log.Write("ffmpeg.exe nicht gefunden");
            tray.ShowBalloonTip(10000, "Clipsy", "ffmpeg.exe fehlt – bitte das komplette Release-ZIP entpacken.", ToolTipIcon.Error);
        }
        else
        {
            recorder = new Recorder(ff, settings);
            recorder.SetTarget(TargetTracker.DesktopMonitor(settings.Monitor));
            recorder.SetEnabled(true); // nach jedem Start (z. B. PC-Neustart) immer wieder AN
            compressor = new PostCompressor(ff);
            PostCompressor.CleanLeftovers(settings.OutputFolder);
            _ = CodecSupport.CheckAsync(); // Video-Erweiterungen schon mal im Hintergrund prüfen
        }

        // Zweiter Start der EXE → Zahnrad öffnen
        var ui = SynchronizationContext.Current;
        ThreadPool.RegisterWaitForSingleObject(showSettings, (_, _) => ui?.Post(_ => OpenSettings(), null),
                                               null, Timeout.Infinite, executeOnlyOnce: false);

        RegisterHotkeys();
        AnnounceUpdate();
        timer.Tick += (_, _) => OnTick();
        timer.Start();
        UpdateVisuals();
    }

    void OnTick()
    {
        if (recorder is null) return;
        var game = StableGame(TargetTracker.FindFullscreenForeground());
        if (recorder.Enabled)
        {
            if (game is not null)
                recorder.SetTarget(game);
            else if (recorder.Target is not { IsWindow: true } t || !Native.IsWindow(t.Hwnd))
                recorder.SetTarget(TargetTracker.DesktopMonitor(settings.Monitor)); // kein Spiel / Spiel beendet / Monitor geändert
        }
        recorder.Tick();
        compressor?.Tick(gameRunning: game is not null);
        UpdateVisuals();
        UpdateTick(gameRunning: recorder.Target is { IsWindow: true });
    }

    void UpdateTick(bool gameRunning)
    {
        ShowPendingAnnounce();
        updater.Tick(settings.AutoUpdate);

        if (updater.ManualOnly is { } v && !updateHintShown)
        {
            updateHintShown = true;
            balloonClick = () => Process.Start(new ProcessStartInfo(Updater.ReleasesUrl) { UseShellExecute = true });
            tray.ShowBalloonTip(10000, $"Clipsy {v} ist da",
                "Der Programmordner ist schreibgeschützt, deshalb kein automatisches Update. Hier klicken zum Herunterladen.", ToolTipIcon.Info);
        }

        // Im laufenden Betrieb nur, wenn es nicht stört: kein Spiel, kein Speichern, Einstellungen zu und
        // 3 Min. keine Eingabe – liegt das Update schon 24 h bereit, reicht „kein Spiel“ (Neustart dauert Sekunden).
        // Hauptweg ist sowieso der nächste Programmstart (siehe Program.cs).
        if (updater.Ready is null || !settings.AutoUpdate || gameRunning || saving || settingsForm is not null) return;
        bool overdue = DateTime.UtcNow - updater.ReadySinceUtc > TimeSpan.FromHours(24);
        if (!overdue && Updater.IdleTime() < TimeSpan.FromMinutes(3)) return;
        if (overdue && Updater.IdleTime() < TimeSpan.FromMinutes(3))
            Log.Write("Update liegt seit 24 h bereit – installiere jetzt (kein Spiel aktiv)");
        if (!updater.Install()) return;
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, ArgumentList = { "--after-update", Environment.ProcessId.ToString() } });
            Quit();
        }
        catch (Exception ex) { Log.Write($"Neustart nach Update fehlgeschlagen: {ex.Message}"); }
    }

    /// <summary>
    /// Ein Vollbild-Fenster wird erst nach 3 s als Spiel übernommen. Sonst startet jeder kurze Vollbild-Moment
    /// (Snipping Tool, Alt+Tab …) die Aufnahme neu, der Puffer ist weg und F10 geht ein paar Sekunden nicht.
    /// </summary>
    CaptureTarget? StableGame(CaptureTarget? candidate)
    {
        if (candidate is null) { pendingGame = null; pendingTicks = 0; return null; }
        if (recorder?.Target is { } cur && cur.Hwnd == candidate.Hwnd && cur.Monitor == candidate.Monitor) return candidate;
        if (pendingGame is null || pendingGame.Hwnd != candidate.Hwnd) { pendingGame = candidate; pendingTicks = 0; }
        return ++pendingTicks >= 3 ? candidate : null;
    }

    /// <summary>Nach einem Update einmal kurz Bescheid geben.</summary>
    void AnnounceUpdate()
    {
        var now = Updater.Current.ToString(3);
        if (settings.LastVersion == now) return;
        bool updated = settings.LastVersion.Length > 0;
        settings.LastVersion = now;
        try { settings.Save(); } catch (Exception ex) { Log.Write($"Speichern fehlgeschlagen: {ex.Message}"); }
        // Updates laufen nur, wenn niemand am PC ist → Meldung erst zeigen, wenn wieder jemand Maus/Tastatur benutzt
        if (updated) pendingAnnounce = now;
    }

    string? pendingAnnounce;

    void ShowPendingAnnounce()
    {
        if (pendingAnnounce is null || Updater.IdleTime() > TimeSpan.FromSeconds(2)) return;
        Notify($"Clipsy aktualisiert auf {pendingAnnounce}", "Läuft weiter wie gewohnt", Brand.Accent, ToastIcon.Check);
        pendingAnnounce = null;
    }

    void RegisterHotkeys()
    {
        hotkeys.UnregisterAll();
        if (hotkeysPaused) return;
        var failed = new List<string>();
        if (Hotkey.TryParse(settings.ClipHotkey, out var clip) && !hotkeys.Register(clip, SaveClip))
            failed.Add(settings.ClipHotkey);
        if (Hotkey.TryParse(settings.ToggleHotkey, out var toggle) && !hotkeys.Register(toggle, Toggle))
            failed.Add(settings.ToggleHotkey);
        if (failed.Count > 0)
            tray.ShowBalloonTip(6000, "Clipsy", $"Taste schon belegt: {string.Join(", ", failed)} – bitte im ⚙ ändern.", ToolTipIcon.Warning);
        clipItem.Text = $"Clip speichern ({settings.ClipHotkey})";
    }

    void Notify(string title, string subtitle, Color accent, ToastIcon icon, string? clipPath = null)
    {
        // Im Spiel nicht anklickbar, damit die Meldung dort keine Klicks abfängt
        bool inGame = recorder?.Target is { IsWindow: true };
        if (settings.ShowToast)
            toast.ShowMessage(title, subtitle, accent, icon, settings.ToastCorner, TargetTracker.ScreenOf(recorder?.Target), clipPath, clickable: !inGame);
    }

    async void SaveClip()
    {
        if (recorder is null) return;
        if (saving)
        {
            Log.Write("Clip-Taste: ignoriert, vorheriger Clip wird noch gespeichert");
            return;
        }
        if (!recorder.Enabled)
        {
            Log.Write("Clip-Taste: Clipsy ist pausiert");
            overlay.Flash(Brand.Red);
            Notify("Clipsy ist pausiert", string.IsNullOrEmpty(settings.ToggleHotkey)
                ? "Über das Tray-Menü wieder aktivieren" : $"Mit {settings.ToggleHotkey} wieder aktivieren", Brand.Red, ToastIcon.Pause);
            return;
        }
        if (recorder.State != RecorderState.Recording)
        {
            Log.Write($"Clip-Taste: Aufnahme noch nicht bereit ({recorder.State})");
            overlay.Flash(Brand.Orange);
            Notify("Noch kein Clip möglich", "Aufnahme startet gerade – gleich nochmal", Brand.Orange, ToastIcon.Warn);
            return;
        }
        saving = true;
        Log.Write("Clip-Taste: speichere …");
        overlay.Flash(Color.White);
        try
        {
            var path = await recorder.SaveClipAsync();
            if (path is not null)
            {
                if (settings.ClipSound) SystemSounds.Asterisk.Play();
                var mb = new FileInfo(path).Length / 1048576.0;
                Notify("Clip gespeichert", $"{AppSettings.LengthLabel(settings.ClipSeconds)} · {mb:0.0} MB", Brand.Accent, ToastIcon.Check, path);
                overlay.Flash(Brand.Accent);
                // Schon als AV1 aufgenommen (RTX 40/50 usw.) → Nachkomprimieren bringt nichts
                if (settings.PostCompress && !FfmpegArgs.IsAv1(recorder.Encoder ?? "")) compressor?.Enqueue(path);
                _ = HintMissingCodecAsync();
            }
            else
            {
                overlay.Flash(Brand.Red);
                Notify("Clip fehlgeschlagen", "Aufnahme läuft weiter – Details im Log", Brand.Red, ToastIcon.Warn);
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Clip-Fehler: {ex}");
            overlay.Flash(Brand.Red);
            Notify("Clip fehlgeschlagen", "Aufnahme läuft weiter – Details im Log", Brand.Red, ToastIcon.Warn);
        }
        finally { saving = false; }
    }

    /// <summary>Einmal pro Start: Hinweis, falls Windows die Clips ohne Erweiterung nicht abspielen kann.</summary>
    async Task HintMissingCodecAsync()
    {
        if (codecHintShown) return;
        var missing = CodecSupport.Missing(await CodecSupport.CheckAsync(), recorder?.Encoder, settings.PostCompress);
        if (missing is null) return;
        codecHintShown = true;
        balloonClick = () => CodecSupport.OpenStore(missing);
        var price = missing == "AV1" ? "kostenlos" : "0,99 €";
        tray.ShowBalloonTip(10000, $"{missing}-Erweiterung fehlt",
            $"Die Windows-Medienwiedergabe braucht die {missing}-Erweiterung ({price}), um deine Clips abzuspielen. " +
            "Browser, Discord und VLC gehen auch ohne. Hier klicken, um sie im Microsoft Store zu öffnen.", ToolTipIcon.Info);
    }

    void Toggle()
    {
        if (recorder is null) return;
        recorder.SetEnabled(!recorder.Enabled);
        recorder.Tick();
        UpdateVisuals();
        if (recorder.Enabled) Notify("Clipsy aktiv", $"{settings.ClipHotkey} speichert die letzten {AppSettings.LengthLabel(settings.ClipSeconds)}", Brand.Green, ToastIcon.Play);
        else Notify("Clipsy pausiert", "Nach einem Neustart automatisch wieder an", Brand.Red, ToastIcon.Pause);
    }

    (bool enabled, string text, Color color) Status()
    {
        if (recorder is null) return (false, "ffmpeg fehlt", Brand.Red);
        return recorder.State switch
        {
            RecorderState.Off => (false, "Pausiert", Brand.Red),
            RecorderState.Recording => (true, $"Aktiv – {recorder.Mode}", Brand.Green),
            RecorderState.Error => (true, "Fehler – starte neu …", Brand.Orange),
            _ => (true, "Startet …", Brand.Orange),
        };
    }

    void UpdateVisuals()
    {
        var (enabled, text, color) = Status();
        overlay.SetScreen(TargetTracker.ScreenOf(recorder?.Target)); // Punkt auf dem Monitor, der aufgenommen wird
        overlay.SetColor(color);
        overlay.SetInGame(recorder?.Target is { IsWindow: true });
        overlay.UpdateVisibility();
        tray.Icon = IconFor(color);
        var tip = $"Clipsy – {text}";
        tray.Text = tip.Length > 63 ? tip[..63] : tip;
        toggleItem.Text = enabled ? "⏸ Pausieren" : "▶ Aktivieren";
    }

    Icon IconFor(Color c)
    {
        if (!icons.TryGetValue(c, out var icon))
            icons[c] = icon = Brand.StatusIcon(c);
        return icon;
    }

    void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(settings.OutputFolder);
            Process.Start(new ProcessStartInfo { FileName = settings.OutputFolder, UseShellExecute = true });
        }
        catch (Exception ex) { Log.Write($"Ordner öffnen fehlgeschlagen: {ex.Message}"); }
    }

    void OpenSettings()
    {
        if (settingsForm is not null)
        {
            if (settingsForm.WindowState == FormWindowState.Minimized) settingsForm.WindowState = FormWindowState.Normal;
            settingsForm.Activate();
            return;
        }

        Action<AppSettings> onSaved = s =>
        {
            settings = s;
            try { settings.Save(); } catch (Exception ex) { Log.Write($"Speichern fehlgeschlagen: {ex.Message}"); }
            Autostart.Apply(settings.Autostart);
            recorder?.ApplySettings(settings);
            overlay.SetCorner(settings.OverlayCorner);
            overlay.SetWanted(settings.ShowOverlay);
            codecHintShown = false;
            RegisterHotkeys(); // geänderte Tasten sofort aktiv (außer während einer Tasten-Aufnahme)
        };
        if (WebSettingsForm.IsAvailable())
        {
            var web = new WebSettingsForm(settings, () => recorder?.Encoder, Status, () => recorder?.Mode ?? "–", Toggle, OpenFolder);
            web.Saved += onSaved;
            // F10 & Co. bleiben aktiv, solange das Fenster offen ist – nur beim Aufnehmen einer Taste kurz aus
            web.RecordingKeys += on => { hotkeysPaused = on; RegisterHotkeys(); };
            settingsForm = web;
        }
        else
        {
            // Ohne WebView2-Laufzeit (sehr selten): schlichtes Fenster
            var classic = new SettingsForm(settings, () => recorder?.Encoder, Status, Toggle, OpenFolder);
            classic.Saved += onSaved;
            hotkeysPaused = true; // einfaches Fenster: Tasten-Feld braucht die Tasten, solange es offen ist
            RegisterHotkeys();
            settingsForm = classic;
        }
        settingsForm.FormClosed += (_, _) =>
        {
            settingsForm = null;
            hotkeysPaused = false;
            RegisterHotkeys();
        };
        settingsForm.Show();
        settingsForm.Activate();
    }

    void Quit()
    {
        timer.Stop();
        hotkeys.Dispose();
        compressor?.Dispose();
        recorder?.Dispose();
        tray.Visible = false;
        tray.Dispose();
        toast.Close();
        overlay.Close();
        ExitThread();
    }
}
