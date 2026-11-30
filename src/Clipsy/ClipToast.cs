using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Clipsy;

public enum ToastCorner { TopRight, BottomRight }

public enum ToastIcon { Check, Warn, Pause, Play }

/// <summary>
/// Kurze Meldung, die von rechts hereingleitet (oben rechts oder unten rechts über der Taskleiste),
/// ca. 2,5 s stehen bleibt und wieder hinausgleitet. Nie in Aufnahmen sichtbar.
/// Nach einem Clip (außerhalb von Spielen) anklickbar: öffnet den Ordner mit markiertem Clip.
/// Solange die Maus darauf liegt, bleibt sie stehen.
/// </summary>
internal sealed class ClipToast : AlphaWindow
{
    const int InMs = 220, HoldMs = 2800, OutMs = 240, SlidePx = 70;
    readonly System.Windows.Forms.Timer anim = new() { Interval = 15 };
    readonly Stopwatch clock = new();
    Bitmap? card;
    Point target;
    string? openPath;
    double scale = 1;

    public ClipToast()
    {
        anim.Tick += (_, _) => Step();
        Cursor = Cursors.Hand;
    }

    /// <param name="clipPath">Gespeicherter Clip → Klick öffnet den Ordner (nur wenn <paramref name="clickable"/>).</param>
    /// <param name="clickable">false im Spiel, damit die Meldung dort keine Klicks abfängt.</param>
    public void ShowMessage(string title, string subtitle, Color accent, ToastIcon icon, ToastCorner corner,
                            string? clipPath = null, bool clickable = true)
    {
        var screen = Screen.PrimaryScreen ?? Screen.AllScreens[0];
        scale = MonitorScale(screen);
        openPath = clickable ? clipPath : null;

        card?.Dispose();
        card = RenderCard(title, subtitle, accent, icon, openPath is not null);
        var wa = screen.WorkingArea; // ohne Taskleiste
        int m = (int)(16 * scale);
        target = corner == ToastCorner.BottomRight
            ? new Point(wa.Right - card.Width - m, wa.Bottom - card.Height - m)
            : new Point(wa.Right - card.Width - m, wa.Top + m);

        if (!Visible) Show();
        SetClickThrough(openPath is null);
        KeepOnTop();
        holdStartMs = InMs;
        clock.Restart();
        anim.Start();
        Step();
    }

    bool Hovered => openPath is not null && card is not null &&
                    new Rectangle(target, card.Size).Contains(Cursor.Position);

    void Step()
    {
        if (card is null) return;
        double t = clock.Elapsed.TotalMilliseconds;
        double slide, alpha;
        if (t < InMs)
        {
            double p = 1 - Math.Pow(1 - t / InMs, 3); // ease-out
            slide = (1 - p) * SlidePx; alpha = p;
        }
        else
        {
            if (Hovered) holdStartMs = t; // Maus drauf → Meldung bleibt stehen
            double h = t - holdStartMs;
            if (h < HoldMs) { slide = 0; alpha = 1; }
            else if (h < HoldMs + OutMs)
            {
                double p = Math.Pow((h - HoldMs) / OutMs, 2); // ease-in
                slide = p * SlidePx; alpha = 1 - p;
            }
            else
            {
                Close_();
                return;
            }
        }
        Present(card, new Point(target.X + (int)(slide * scale), target.Y), (byte)Math.Clamp(alpha * 255, 0, 255));
    }

    double holdStartMs = InMs;

    void Close_()
    {
        anim.Stop();
        openPath = null;
        SetClickThrough(true);
        Hide();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var path = openPath;
        if (e.Button != MouseButtons.Left || path is null) return;
        try
        {
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir))
                Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex) { Log.Write($"Clip-Ordner öffnen fehlgeschlagen: {ex.Message}"); }
        Close_();
    }

    Bitmap RenderCard(string title, string subtitle, Color accent, ToastIcon icon, bool clickable)
    {
        double s = scale;
        int w = (int)(300 * s), h = (int)(64 * s), shadow = (int)(14 * s);
        float radius = (float)(14 * s);
        float F(double v) => (float)(v * s);

        // 1) Inhalt auf deckendem Bild zeichnen → ClearType-Schrift (scharf statt verpixelt)
        using var face = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(face))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Color.FromArgb(30, 30, 30));

            // Rundes Symbol links
            float d = F(36), ix = F(14), iy = (h - d) / 2f, cx = ix + d / 2, cy = iy + d / 2;
            using (var ib = new SolidBrush(Color.FromArgb(38, accent))) g.FillEllipse(ib, ix, iy, d, d);
            using (var pen = new Pen(accent, F(2.2)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var fill = new SolidBrush(accent))
            {
                switch (icon)
                {
                    case ToastIcon.Check:
                        g.DrawLines(pen, new PointF[] { new(cx - F(6.5), cy + F(0.5)), new(cx - F(2), cy + F(5)), new(cx + F(7), cy - F(4.5)) });
                        break;
                    case ToastIcon.Warn:
                        g.DrawLine(pen, cx, cy - F(7), cx, cy + F(2));
                        g.FillEllipse(fill, cx - F(1.6), cy + F(5), F(3.2), F(3.2));
                        break;
                    case ToastIcon.Pause:
                        g.DrawLine(pen, cx - F(3.5), cy - F(6), cx - F(3.5), cy + F(6));
                        g.DrawLine(pen, cx + F(3.5), cy - F(6), cx + F(3.5), cy + F(6));
                        break;
                    case ToastIcon.Play:
                        g.FillPolygon(fill, new PointF[] { new(cx - F(4), cy - F(6.5)), new(cx + F(7), cy), new(cx - F(4), cy + F(6.5)) });
                        break;
                }
            }

            float tx = F(62), tw = w - tx - (clickable ? F(36) : F(16));
            using var titleFont = new Font("Segoe UI Semibold", 10.5f * (float)s, FontStyle.Regular, GraphicsUnit.Point);
            using var subFont = new Font("Segoe UI", 9f * (float)s, FontStyle.Regular, GraphicsUnit.Point);
            using var white = new SolidBrush(Color.FromArgb(242, 242, 242));
            using var grey = new SolidBrush(Color.FromArgb(150, 150, 150));
            using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(title, titleFont, white, new RectangleF(tx, F(12), tw, F(22)), fmt);
            g.DrawString(subtitle, subFont, grey, new RectangleF(tx, F(34), tw, F(20)), fmt);

            if (clickable)
            {
                // Pfeil rechts: „klicken öffnet den Ordner“
                float ax = w - F(20), ay = h / 2f, a = F(4.5);
                using var pen = new Pen(Color.FromArgb(120, 120, 120), F(1.8)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                g.DrawLines(pen, new PointF[] { new(ax - a / 2, ay - a), new(ax + a / 2, ay), new(ax - a / 2, ay + a) });
            }
        }

        // 2) Abgerundet mit weichem Schatten auf transparentes Bild setzen
        var bmp = new Bitmap(w + shadow * 2, h + shadow * 2, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            for (int i = shadow; i > 0; i -= Math.Max(1, shadow / 6))
            {
                using var sp = Brand.RoundedRect(new RectangleF(shadow - i * 0.5f, shadow - i * 0.2f, w + i, h + i), radius + i);
                using var sb = new SolidBrush(Color.FromArgb(12, 0, 0, 0));
                g.FillPath(sb, sp);
            }
            var r = new RectangleF(shadow, shadow, w, h);
            using var path = Brand.RoundedRect(r, radius);
            using (var tb = new TextureBrush(face, WrapMode.Clamp))
            {
                tb.TranslateTransform(shadow, shadow);
                g.FillPath(tb, path);
            }
            using var border = new Pen(Color.FromArgb(28, 255, 255, 255), (float)Math.Max(1, s));
            g.DrawPath(border, path);
        }
        return bmp;
    }

    /// <summary>Echte Skalierung des Monitors (125 %, 150 % …) – sonst wird die Meldung unscharf hochgezogen.</summary>
    static double MonitorScale(Screen screen)
    {
        try
        {
            var mon = Native.MonitorFromPoint(new Native.POINT { X = screen.Bounds.Left + 1, Y = screen.Bounds.Top + 1 }, 2);
            if (GetDpiForMonitor(mon, 0, out uint dpi, out _) == 0 && dpi > 0) return dpi / 96.0;
        }
        catch { }
        using var g = Graphics.FromHwnd(IntPtr.Zero);
        return g.DpiX / 96.0;
    }

    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    protected override void Dispose(bool disposing)
    {
        if (disposing) { anim.Dispose(); card?.Dispose(); }
        base.Dispose(disposing);
    }
}
