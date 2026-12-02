namespace Clipsy;

/// <summary>
/// Clipsy-Logo mit Status-Punkt in einer Bildschirmecke (grün = an, rot = aus, orange = startet/Fehler).
/// Nie in Aufnahmen sichtbar, klick-durchlässig.
/// Im Spiel nur kurz sichtbar: Ein Fenster über dem Spiel zwingt Windows, jedes Bild mit dem Desktop zusammenzusetzen
/// (kein „Independent Flip“) – das kostet FPS und Eingabeverzögerung. Bei Fehler/Pause/Clip erscheint er wieder.
/// </summary>
internal sealed class StatusOverlay : AlphaWindow
{
    readonly System.Windows.Forms.Timer flashTimer = new() { Interval = 700 };
    readonly System.Windows.Forms.Timer topmostTimer = new() { Interval = 3000 };
    Color color = Brand.Orange;
    Color? flash;
    OverlayCorner corner = OverlayCorner.TopLeft;
    Rectangle bounds = (Screen.PrimaryScreen ?? Screen.AllScreens[0]).Bounds;
    bool wanted, inGame;
    DateTime showUntilUtc;

    static readonly TimeSpan GameStartShow = TimeSpan.FromSeconds(4), FlashShow = TimeSpan.FromSeconds(2.5);

    public StatusOverlay()
    {
        flashTimer.Tick += (_, _) => { flashTimer.Stop(); flash = null; Render(); UpdateVisibility(); };
        topmostTimer.Tick += (_, _) => { if (Visible) KeepOnTop(); };
        topmostTimer.Start();
    }

    int SizePx => (int)Math.Round(28 * DeviceDpi / 96.0);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Render();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) Render();
    }

    public void SetColor(Color c)
    {
        if (c == color) return;
        color = c;
        Render();
        UpdateVisibility();
    }

    public void Flash(Color c)
    {
        flash = c;
        showUntilUtc = DateTime.UtcNow + FlashShow;
        UpdateVisibility();
        Render();
        flashTimer.Stop();
        flashTimer.Start();
    }

    /// <summary>Einstellung „Status-Punkt anzeigen“.</summary>
    public void SetWanted(bool on)
    {
        wanted = on;
        UpdateVisibility();
    }

    /// <summary>Spiel läuft (Fenster wird aufgenommen) → nach kurzer Zeit ausblenden, solange alles grün ist.</summary>
    public void SetInGame(bool on)
    {
        if (on && !inGame) showUntilUtc = DateTime.UtcNow + GameStartShow;
        inGame = on;
        UpdateVisibility();
    }

    /// <summary>Wird auch jede Sekunde aufgerufen, damit die Anzeigezeit abläuft.</summary>
    public void UpdateVisibility()
    {
        bool show = wanted && (!inGame || color != Brand.Green || flash is not null || DateTime.UtcNow < showUntilUtc);
        if (show == Visible) return;
        if (show) Show(); else Hide();
    }

    public void SetScreen(Screen s)
    {
        if (s.Bounds == bounds) return;
        bounds = s.Bounds;
        Render();
    }

    public void SetCorner(OverlayCorner c)
    {
        corner = c;
        Render();
    }

    void Render()
    {
        if (!IsHandleCreated) return;
        int s = SizePx;
        var b = bounds;
        int m = (int)Math.Round(8 * DeviceDpi / 96.0);
        var pos = corner switch
        {
            OverlayCorner.TopRight => new Point(b.Right - s - m, b.Top + m),
            OverlayCorner.BottomLeft => new Point(b.Left + m, b.Bottom - s - m),
            OverlayCorner.BottomRight => new Point(b.Right - s - m, b.Bottom - s - m),
            _ => new Point(b.Left + m, b.Top + m),
        };
        using var bmp = Brand.RenderStatus(s, flash ?? color, badge: 0.34f); // kleiner → Fisch-Auge bleibt sichtbar
        Present(bmp, pos, 235);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { flashTimer.Dispose(); topmostTimer.Dispose(); }
        base.Dispose(disposing);
    }
}
