using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Clipsy;

/// <summary>
/// Auto-Update über GitHub-Releases. Ablauf:
/// 1. Neueste Release-Version abfragen (nur öffentliche GitHub-API, keine Nutzerdaten).
/// 2. ZIP + SHA256-Prüfsumme laden, nur von github.com/&lt;Repo&gt;/releases/download/…
/// 3. Prüfsumme vergleichen, in einen Staging-Ordner entpacken.
/// 4. Installiert wird erst, wenn kein Spiel läuft und der PC ein paar Minuten nicht benutzt wurde:
///    laufende Dateien werden in *.old umbenannt (Windows erlaubt das), neue an ihre Stelle verschoben,
///    dann startet Clipsy neu. Die *.old-Dateien räumt der nächste Start weg.
/// </summary>
internal sealed class Updater
{
    public const string Repo = "SoufianElMakhfi/clipsy";
    const string AssetName = "Clipsy-win64.zip";
    const long MaxZipBytes = 300L * 1024 * 1024;

    static readonly HttpClient http = CreateClient();

    readonly string root = Path.Combine(Log.Dir, "update");
    string StagingDir => Path.Combine(root, "staged");

    bool busy;
    DateTime nextCheckUtc = DateTime.UtcNow.AddSeconds(90); // nicht direkt beim Hochfahren

    /// <summary>Fertig geladene und geprüfte Version, bereit zur Installation.</summary>
    public Version? Ready { get; private set; }

    /// <summary>Gefundene Version, die nicht automatisch installiert werden kann (Ordner nicht beschreibbar).</summary>
    public Version? ManualOnly { get; private set; }

    public static Version Current => ParseVersion(Application.ProductVersion) ?? new Version(0, 0, 0);

    public static string ReleasesUrl => $"https://github.com/{Repo}/releases/latest";

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Clipsy-Updater"); // GitHub verlangt einen User-Agent
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    /// <summary>"v0.9.0", "0.9.0+abc" → 0.9.0</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().TrimStart('v', 'V');
        int cut = t.IndexOfAny(['+', '-', ' ']);
        if (cut >= 0) t = t[..cut];
        return Version.TryParse(t, out var v) ? v : null;
    }

    /// <summary>Nur Downloads aus den Releases dieses Repos zulassen.</summary>
    public static bool IsTrustedUrl(string? url) =>
        url is not null && url.StartsWith($"https://github.com/{Repo}/releases/download/", StringComparison.Ordinal);

    /// <summary>Erste 64-stellige Hex-Folge aus einer .sha256-Datei.</summary>
    public static string? ParseSha256(string text)
    {
        var token = text.Split([' ', '\t', '\r', '\n', '*'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return token is { Length: 64 } && token.All(Uri.IsHexDigit) ? token.ToLowerInvariant() : null;
    }

    /// <summary>Ca. jede Sekunde vom UI-Timer. Startet bei Bedarf eine Prüfung im Hintergrund.</summary>
    public void Tick(bool enabled)
    {
        if (!enabled || busy || Ready is not null || DateTime.UtcNow < nextCheckUtc) return;
        busy = true;
        nextCheckUtc = DateTime.UtcNow.AddHours(6);
        _ = Task.Run(async () =>
        {
            try { await CheckAndDownloadAsync(); }
            catch (Exception ex)
            {
                Log.Write($"Update-Prüfung fehlgeschlagen: {ex.Message}");
                nextCheckUtc = DateTime.UtcNow.AddHours(1);
            }
            finally { busy = false; }
        });
    }

    async Task CheckAndDownloadAsync()
    {
        var json = JsonNode.Parse(await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest"));
        var latest = ParseVersion((string?)json?["tag_name"]);
        if (latest is null || latest <= Current) return;

        var assets = json?["assets"]?.AsArray() ?? [];
        string? Url(string name) => assets.FirstOrDefault(a => (string?)a?["name"] == name)?["browser_download_url"]?.GetValue<string>();
        var zipUrl = Url(AssetName);
        var shaUrl = Url(AssetName + ".sha256");
        if (!IsTrustedUrl(zipUrl) || !IsTrustedUrl(shaUrl))
        {
            Log.Write($"Update {latest}: Download oder Prüfsumme fehlt im Release – übersprungen");
            return;
        }

        if (!InstallDirWritable())
        {
            Log.Write($"Update {latest} verfügbar, aber Programmordner ist schreibgeschützt – nur Hinweis");
            ManualOnly = latest;
            return;
        }

        var expected = ParseSha256(await http.GetStringAsync(shaUrl)) ?? throw new InvalidDataException("Prüfsumme unlesbar");

        Directory.CreateDirectory(root);
        var zip = Path.Combine(root, AssetName);
        using (var resp = await http.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            resp.EnsureSuccessStatusCode();
            if (resp.Content.Headers.ContentLength > MaxZipBytes) throw new InvalidDataException("Download zu groß");
            await using var src = await resp.Content.ReadAsStreamAsync();
            await using var dst = File.Create(zip);
            await src.CopyToAsync(dst);
        }

        string actual;
        await using (var fs = File.OpenRead(zip)) actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(fs));
        if (actual != expected)
        {
            File.Delete(zip);
            throw new InvalidDataException("Prüfsumme stimmt nicht – Download verworfen");
        }

        if (Directory.Exists(StagingDir)) Directory.Delete(StagingDir, true);
        ZipFile.ExtractToDirectory(zip, StagingDir); // .NET verhindert Pfade außerhalb des Zielordners
        File.Delete(zip);
        if (!File.Exists(Path.Combine(StagingDir, "Clipsy.exe"))) throw new InvalidDataException("Clipsy.exe fehlt im Update");

        Log.Write($"Update {latest} geladen und geprüft – wird installiert, sobald der PC unbenutzt ist");
        Ready = latest;
    }

    static bool InstallDirWritable()
    {
        try
        {
            var probe = Path.Combine(AppContext.BaseDirectory, $".clipsy-write-test-{Environment.ProcessId}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Dateien austauschen. Bei einem Fehler wird alles zurückgerollt.</summary>
    public bool Install()
    {
        var dir = Path.GetFullPath(AppContext.BaseDirectory);
        var done = new List<(string Target, string? Old)>();
        try
        {
            foreach (var src in Directory.EnumerateFiles(StagingDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(StagingDir, src);
                var target = Path.GetFullPath(Path.Combine(dir, rel));
                if (!target.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                string? old = null;
                if (File.Exists(target))
                {
                    old = target + ".old";
                    if (File.Exists(old))
                    {
                        try { File.Delete(old); }
                        catch { old = $"{target}.{Guid.NewGuid():N}.old"; } // alte Kopie läuft noch
                    }
                    File.Move(target, old);
                }
                File.Move(src, target);
                done.Add((target, old));
            }
            Log.Write($"Update {Ready} installiert ({done.Count} Dateien)");
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Update-Installation fehlgeschlagen, stelle alte Version wieder her: {ex.Message}");
            foreach (var (target, old) in Enumerable.Reverse(done))
            {
                try
                {
                    if (old is null) File.Delete(target);
                    else { File.Delete(target); File.Move(old, target); }
                }
                catch { }
            }
            Ready = null;
            return false;
        }
    }

    /// <summary>Beim Start: Reste eines früheren Updates entfernen.</summary>
    public static void CleanupOld()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.old", SearchOption.AllDirectories))
                try { File.Delete(f); } catch { }
            var staged = Path.Combine(Log.Dir, "update");
            if (Directory.Exists(staged)) Directory.Delete(staged, true);
        }
        catch { }
    }

    /// <summary>Wie lange keine Maus-/Tastatureingabe mehr kam.</summary>
    public static TimeSpan IdleTime()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime));
    }

    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize, dwTime; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
}
