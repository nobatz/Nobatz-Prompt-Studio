# H3-Prompt Studio

**Writes prompts for the MiniMax H3 video model, with an AI model running on your own PC.**

[Deutsche Fassung weiter unten](#deutsch)

![Prompting with the four input types](bilder/prompting.png)

## Get started

1. Download the zip file from the **Releases** section of this page.
2. Unpack it (right-click, “Extract All”). A folder in “Documents” works well.
3. Double-click `H3-Prompt-Studio.exe`. You can switch to English at the top.
4. Click “Check my PC”. The app suggests a model that fits. Download it and start.

No LM Studio, no Python, no account needed.

> **Windows warning:** Windows may show “Windows protected your PC”, because the app has no paid signature. If you trust the app, click “More info” and “Run anyway”. You can also build the exe yourself, see below.

## What it does

| Input | Result |
|---|---|
| **I2VA** | a prompt from a start image and your idea |
| **Ref2VA** | a prompt from several reference images, for example a person and a place |
| **FL2VA** | a prompt for the way from a start image to an end image |
| **T2VA** | a prompt from text only |

- **Analyses existing videos:** cuts, camera, movement, speech and sounds become a prompt.
- **English prompts:** you can write your ideas in German or English.
- **Simple by default:** experts can turn on more settings.
- **Up to date:** once a day the app looks for new models and shows them. It never downloads one by itself.
- **Suitability test:** six small tasks show how well a model suits this app.

![Choosing a model](bilder/modelle.png)

## Requirements

- Windows 10 or 11 (64 bit) with Microsoft Edge
- 3 to 12 GB of free space for the smaller models, up to about 24 GB for very large ones
- ideally a graphics card with 8 GB or more. It also works with the processor only, but slower.

So far the app has been tested on one PC with an NVIDIA card (RTX 5080, Windows 11). AMD and Intel cards should work through Vulkan but have not been tested. Reports are welcome in the **Issues** section.

## Privacy

- Your images, videos and texts stay on your PC.
- The app goes online for downloads, for model links you enter and once a day for the public model list on huggingface.co. The daily search can be switched off.
- It asks github.com for a newer engine only when you click the button.
- The window is shown by Microsoft Edge, which may contact Microsoft on its own.
- Everything is in one folder. Every step is written to `protokoll.txt`. To remove the app, delete the folder.

## Build it yourself

Run `bauen.cmd`. It uses the C# compiler that is part of Windows. `quelle\paket.cmd` builds the zip file. The source and its comments are in German.

## Licence

The app is under the [MIT licence](LICENSE.txt). Third-party components and AI models have their own licences, see [LIZENZEN.txt](LIZENZEN.txt).

MiniMax H3 is a product of MiniMax. This is an independent project with no connection to MiniMax.

---

## Deutsch

**Schreibt Prompts für das Videomodell MiniMax H3, mit einem KI-Modell auf deinem eigenen PC.**

### So geht es los

1. Zip-Datei im Bereich **Releases** dieser Seite herunterladen.
2. Entpacken (Rechtsklick, „Alle extrahieren“). Ein Ordner unter „Dokumente“ ist gut geeignet.
3. `H3-Prompt-Studio.exe` doppelklicken.
4. „PC prüfen“ klicken. Die App schlägt ein passendes Modell vor. Herunterladen und loslegen.

LM Studio, Python oder ein Konto brauchst du nicht.

> **Windows-Warnung:** Windows zeigt vielleicht „Der Computer wurde durch Windows geschützt“, weil die App keine gekaufte Signatur hat. Vertraust du ihr, klicke „Weitere Informationen“ und „Trotzdem ausführen“. Du kannst die exe mit `bauen.cmd` auch selbst erzeugen.

### Was die App kann

| Eingabe | Ergebnis |
|---|---|
| **I2VA** | Prompt aus einem Startbild und deiner Idee |
| **Ref2VA** | Prompt aus mehreren Referenzbildern, zum Beispiel Person und Ort |
| **FL2VA** | Prompt für den Weg vom Startbild zum Endbild |
| **T2VA** | Prompt nur aus Text |

- **Fertige Videos auswerten:** Aus Schnitten, Kamera, Bewegung, Sprache und Geräuschen wird ein Prompt.
- **Englische Prompts:** Deine Ideen schreibst du auf Deutsch oder Englisch.
- **Einfach voreingestellt:** Erfahrene können mehr Einstellungen einblenden.
- **Aktuell:** Einmal am Tag sucht die App nach neuen Modellen und zeigt sie an. Von selbst lädt sie keines.
- **Eignungstest:** Sechs kleine Aufgaben zeigen, wie gut ein Modell zur App passt.

### Was du brauchst

- Windows 10 oder 11 (64 Bit) mit Microsoft Edge
- 3 bis 12 GB freien Platz für die kleineren Modelle, bis etwa 24 GB für sehr große
- am besten eine Grafikkarte mit 8 GB oder mehr. Nur mit dem Prozessor geht es auch, aber langsamer.

Getestet ist die App bisher auf einem PC mit NVIDIA-Karte (RTX 5080, Windows 11). Karten von AMD und Intel sollten über Vulkan laufen, sind aber noch nicht getestet. Rückmeldungen gern unter **Issues**.

### Datenschutz

- Deine Bilder, Videos und Texte bleiben auf deinem PC.
- Ins Internet geht die App für Downloads, für Modell-Links, die du eingibst, und einmal am Tag für die öffentliche Modellliste bei huggingface.co. Die tägliche Suche lässt sich abschalten.
- Bei github.com fragt sie nur nach einem neueren Rechenprogramm, wenn du den Knopf klickst.
- Das Fenster zeigt Microsoft Edge an, das selbst Kontakt zu Microsoft aufnehmen kann.
- Alles liegt in einem Ordner. Jeder Schritt steht in `protokoll.txt`. Zum Entfernen löschst du den Ordner.

### Lizenz

Die App steht unter der [MIT-Lizenz](LICENSE.txt). Fremde Bestandteile und KI-Modelle haben eigene Lizenzen, siehe [LIZENZEN.txt](LIZENZEN.txt).

MiniMax H3 ist ein Produkt von MiniMax. Dieses Projekt ist unabhängig und hat keine Verbindung zu MiniMax.
