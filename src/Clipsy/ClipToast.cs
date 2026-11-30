using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Clipsy;

public enum ToastCorner { TopRight, BottomRight }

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
    public void ShowMessage(string title, string subtitle, Color accent, ToastCorner corner,
                            string? clipPath = null, bool clickable = true)
    {
        var screen = Screen.PrimaryScreen ?? Screen.AllScreens[0];
        scale = MonitorScale(screen);
        openPath = clickable ? clipPath : null;

        card?.Dispose();
        card = RenderCard(title, subtitle, accent, openPath is not null);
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

    Bitmap RenderCard(string title, string subtitle, Color accent, bool clickable)
    {
        double s = scale;
        int w = (int)(352 * s), h = (int)(76 * s), shadow = (int)(12 * s);
        float radius = (float)(12 * s);

        // 1) Inhalt auf deckendem Bild zeichnen → ClearType-Schrift (scharf statt verpixelt)
        using var face = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(face))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            using (var bg = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(38, 38, 38), Color.FromArgb(28, 28, 28), 90f))
                g.FillRectangle(bg, 0, 0, w, h);

            // Akzentbalken links (Statusfarbe)
            using (var ab = new SolidBrush(accent))
                g.FillRectangle(ab, 0, 0, (float)(4 * s), h);

            int logo = (int)(42 * s);
            int lx = (int)(18 * s), ly = (h - logo) / 2;
            using (var clip = Brand.RoundedRect(new RectangleF(lx, ly, logo, logo), (float)(9 * s)))
            {
                g.SetClip(clip);
                g.DrawImage(Brand.Logo, lx, ly, logo, logo);
                g.ResetClip();
            }

            float tx = (float)(74 * s);
            float right = clickable ? (float)(40 * s) : (float)(16 * s);
            float tw = w - tx - right;
            using var titleFont = new Font("Segoe UI Semibold", 11.5f * (float)s, FontStyle.Regular, GraphicsUnit.Point);
            using var subFont = new Font("Segoe UI", 9f * (float)s, FontStyle.Regular, GraphicsUnit.Point);
            using var white = new SolidBrush(Color.FromArgb(244, 244, 244));
            using var grey = new SolidBrush(Color.FromArgb(160, 160, 160));
            using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(title, titleFont, white, new RectangleF(tx, (float)(15 * s), tw, (float)(24 * s)), fmt);
            g.DrawString(subtitle, subFont, grey, new RectangleF(tx, (float)(41 * s), tw, (float)(20 * s)), fmt);

            if (clickable)
            {
                // Ordner-Pfeil rechts: „hier klicken“
                float cx = w - (float)(22 * s), cy = h / 2f, d = (float)(5 * s);
                using var pen = new Pen(Brand.Accent, (float)(2 * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                g.DrawLines(pen, new PointF[] { new(cx - d / 2, cy - d), new(cx + d / 2, cy), new(cx - d / 2, cy + d) });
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
            using var border = new Pen(Color.FromArgb(40, 255, 255, 255), (float)Math.Max(1, s));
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
