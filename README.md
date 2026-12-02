<p align="center">
  <img src="src/Clipsy/Assets/clipsy.png" width="112" alt="Clipsy-Logo">
</p>

<h1 align="center">Clipsy</h1>

<p align="center">
  Leichtgewichtiger Game-Clipper für Windows 10/11.<br>
  Läuft unsichtbar im Hintergrund und speichert auf Tastendruck die letzten Sekunden als MP4.
</p>

## Funktionen

- **F10** speichert einen Clip (Standard: letzte 1,5 Minuten, 1080p30)
- **Ohne Overlays:** nimmt direkt das Spielfenster auf (Windows Graphics Capture), nicht den Bildschirm –
  Fenster darüber (Discord-Overlay, Benachrichtigungen, Clipsys Status-Punkt …) landen nicht im Clip
- **Status-Logo:** Clipsy-Logo mit Punkt – grün = Clippen an, rot = pausiert, gelb = startet. Nie in Aufnahmen sichtbar.
  Im Spiel blendet es sich nach 4 s aus (ein Fenster über dem Spiel kostet FPS) und erscheint bei Clip, Pause oder Fehler kurz wieder
- **Clip-Meldung:** gleitet nach dem Speichern von rechts herein (oben rechts oder unten rechts über der Taskleiste).
  Ein Klick öffnet den Clip-Ordner mit dem neuen Clip markiert (im Spiel bleibt sie klick-durchlässig)
- **Mehrere Monitore:** ohne Spiel wird der Hauptmonitor aufgenommen (im ⚙ änderbar), Spiele werden auf jedem
  Monitor erkannt. Meldung und Status-Punkt erscheinen auf dem Monitor, der gerade aufgenommen wird
- **Abspiel-Hinweis:** fehlt Windows die AV1- bzw. HEVC-Erweiterung für die Medienwiedergabe, weist Clipsy darauf hin
  und öffnet auf Klick den Microsoft Store
- **Zahnrad öffnen:** Doppelklick aufs Tray-Icon – oder `Clipsy.exe` einfach nochmal starten
- **Immer an:** startet mit Windows und ist nach jedem Neustart automatisch wieder aktiv –
  auch wenn man es vorher deaktiviert hat
- **⚙ Einstellungen** (Tray-Icon → Doppelklick): Qualität 720p / 1080p, 30 FPS (Standard, weniger Leistung im Spiel) / 60 FPS,
  Clip-Länge (15 s bis 5 Min), Tasten ändern, Speicherort, Status-Punkt, Autostart
- **Audiogeräte:** Spiel-Sound und Mikrofon wählbar – „Automatisch“ bevorzugt USB-Geräte (Headset, USB-Mikro),
  sonst Windows-Standard; Ein-/Ausstecken wird erkannt. Mikrofon ist standardmäßig aus.
- **Lautstärke:** Regler für Spiel-Sound (0–100 %) und Mikrofon (0–200 %, Standard 50 %) – wirkt sofort,
  ohne die Aufnahme neu zu starten
- **Automatische Updates:** Clipsy prüft alle 6 Stunden die GitHub-Releases, lädt neue Versionen herunter,
  prüft die SHA256-Prüfsumme und installiert beim nächsten Start von Clipsy (meist PC-Start). Läuft der PC durch:
  sobald kein Spiel läuft und der PC 3 Minuten unbenutzt ist, spätestens nach 24 Stunden im nächsten Moment ohne Spiel.
  Abschaltbar im ⚙. Liegt Clipsy in einem schreibgeschützten Ordner (z. B. `C:\Program Files`), kommt nur ein Hinweis.
- **Clip-Ordner öffnen** direkt aus Tray-Menü oder Einstellungen
- **Wenig FPS-Verlust:** Das Bild bleibt wie bei ShadowPlay komplett auf der Grafikkarte (NVIDIA), sonst rechnet
  der Hardware-Encoder die Farben selbst um (keine CPU-Umrechnung). Clipsy testet beim Start, welcher Weg auf dem PC
  klappt, und nimmt den schnellsten. ffmpeg läuft mit niedriger Priorität – das Spiel hat immer Vorrang
- Hardware-Encoding automatisch (NVIDIA NVENC → AMD AMF → Intel QSV → CPU), qualitätsbasiert.
  Format „Automatisch“: **AV1**, wenn die Grafikkarte es kann (RTX 40/50, RX 7000/9000, Intel Arc),
  sonst **HEVC** (30-s-Clip 1080p60 ≈ 22 MB statt 71 MB, ohne sichtbaren Unterschied), sonst H.264
- **Nachkomprimieren (optional):** Clips werden im Hintergrund zu AV1 umgerechnet (≈ 60 % kleiner),
  nur wenn kein Spiel läuft, mit niedrigster Priorität. Original wird erst ersetzt, wenn AV1 fertig und kleiner ist.

## Installation

1. Unter **Releases** `Clipsy-win64.zip` herunterladen
2. Entpacken, z. B. nach `C:\Programme\Clipsy` oder `%LOCALAPPDATA%\Clipsy-App`
3. `Clipsy.exe` starten – fertig (Autostart richtet sich selbst ein)

Clips landen standardmäßig in `Videos\Clipsy`.

## Tasten (Standard)

| Taste | Aktion |
|---|---|
| `F10` | Clip speichern |
| `Ctrl+Shift+F10` | Clippen an/aus |

## Wichtig zu Overlays

- **Separate Overlay-Fenster** (aktuelles Discord-Overlay, Xbox Game Bar, Benachrichtigungen) → werden ignoriert.
- **In-Game-Overlays, die direkt ins Spielbild gezeichnet werden** (z. B. Steam-Overlay, ältere Overlays,
  FPS-Zähler von Afterburner/RTSS) sind Teil des Spielbilds. Die lassen sich ohne DLL-Injection nicht
  herausfiltern – und Injection riskiert Anti-Cheat-Banns. Diese Overlays daher im jeweiligen Programm abschalten.
- Spiele im **exklusiven Vollbild** zeigen den Status-Punkt evtl. nicht an (das Clippen funktioniert trotzdem).
  Empfehlung: „Randloses Fenster“ / „Borderless“ im Spiel nutzen.
- Wird ein Spiel nicht als Vollbild erkannt (z. B. kleines Fenster), nimmt Clipsy den Bildschirm auf.
- Ein Vollbild-Fenster zählt erst nach 3 Sekunden als Spiel – kurze Vollbild-Momente (Snipping Tool, Alt+Tab)
  unterbrechen die Aufnahme so nicht.

## Technik

- .NET 10 WinForms (Tray-App), ffmpeg (`gfxcapture` + Hardware-Encoder) als Aufnahme-Engine
- Ringpuffer aus 2-s-Segmenten in `%LOCALAPPDATA%\Clipsy\buffer`, Clip = verlustfreies Zusammenfügen
- Spiel-Sound per WASAPI-Loopback (NAudio)
- Einstellungen: `%APPDATA%\Clipsy\settings.json`, Log: `%LOCALAPPDATA%\Clipsy\clipsy.log`

## Bauen

Wird automatisch über GitHub Actions gebaut (`.github/workflows/build.yml`). Lokal:

```
dotnet test tests/Clipsy.Tests/Clipsy.Tests.csproj
dotnet publish src/Clipsy/Clipsy.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o out/Clipsy
```

Danach `ffmpeg.exe` (Build mit `gfxcapture`, z. B. BtbN „master“) nach `out/Clipsy/ffmpeg/` legen.

## Lizenz

MIT. Das gebündelte ffmpeg steht unter GPL (Lizenz liegt im Ordner `ffmpeg/`).
