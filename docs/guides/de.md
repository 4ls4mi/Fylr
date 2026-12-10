# Erste Schritte mit Fylr

[Alle Sprachen](README.md) · [Fylr 0.3.79](https://github.com/4ls4mi/Fylr/releases/tag/v0.3.79) · [Fylr auf GitHub](https://github.com/4ls4mi/Fylr)

## Installieren und aktualisieren

Lade `Fylr-0.3.79-x64-setup.exe` herunter und führe die Datei unter Windows x64 aus. Fehlt die .NET 10 Desktop Runtime auf dem PC, installiert das Setup sie selbst; bestätige dazu die Windows-Abfrage. Starte Fylr über das Startmenü oder wähle am Ende der Installation **Open Fylr**. Öffne in Fylr **Main menu → Updates → Check for updates**. Dort kannst du Updates herunterladen und installieren oder automatische Updates aktivieren.

## Dateien durchsuchen und die Ansicht anpassen

- Fylr öffnet standardmäßig **This PC**. Klicke auf **Devices and drives**, um die Laufwerke ein- oder auszuklappen. Unter **Home** findest du **Quick access**, **Favourites & shared** und deine letzten Aktivitäten. Wenn Fylr auf Home starten soll, ändere **Open Fylr to** unter **Settings → Navigation → Tabs and workspaces**.
- Im Seitenleistenmenü gibt es **Full**, **Icons only** und **Hidden**. Im Modus Full kannst du die Breite am Trenner ändern. Mit **Show navigation panel** neben der Zurück-Schaltfläche blendest du die Seitenleiste wieder ein. Klappe unten den Bereich **Windows** für Systemwerkzeuge auf.
- Klicke auf einen Teil des angezeigten Pfads, um dorthin zu wechseln. Der Pfeil daneben listet die Ordner und Archive auf, die direkt darin liegen. Klicke in einen freien Bereich der Adressleiste, um zuletzt verwendete Pfade zu sehen, oder bearbeite den Pfad mit **Strg+L**. Unter **View** kannst du Symbolgrößen sowie **List**, **Details**, **Tiles** und **Content** wählen.
- **Strg+T** öffnet einen Tab, **Strg+K** die Suche und **Alt+↑** den übergeordneten Ordner. **Strg+A** wählt alles aus. Mit **Strg+Klick** fügst du einzelne Einträge hinzu oder entfernst sie aus der Auswahl. Mit **Umschalt+Klick** wählst du einen Bereich. Ziehe von einer freien Stelle aus ein Auswahlrechteck auf.

Das ursprüngliche Design stellst du mit **Fylr default** unter **Settings → Appearance → Whole-app design** wieder her.

## Einträge ausblenden oder schützen

- Klicke mit der rechten Maustaste auf einen Eintrag und wähle **Hide**. **View → Show → Hidden items** zeigt gewöhnliche ausgeblendete Einträge gedimmt an. **Unhide** im Kontextmenü entfernt das Attribut „Ausgeblendet“. Der Inhalt bleibt lesbar.
- Mit **Lock with password…** verschlüsselst du eine Datei oder einen Ordner am bisherigen Speicherort. Beim Öffnen in Fylr gibst du das Passwort ein, woraufhin Fylr den Eintrag wiederherstellt. Sperre ihn nach der Nutzung erneut. **Protect copy with password…** erstellt eine separate verschlüsselte `.fylrlock`-Datei. Das Original bleibt lesbar.
- Bei einer ausführbaren Datei oder unterstützten Verknüpfung lässt sich mit **Require password to launch in Fylr…** eine Passwortabfrage vor dem Start einrichten. Beim direkten Start über Windows kann diese Abfrage umgangen werden.

## Eigenschaften, Papierkorb und Systemsteuerung

Wähle einen Eintrag aus und drücke **Alt+Eingabe**, oder öffne per Rechtsklick **Properties**. Je nach Eintrag erscheinen Registerkarten wie **Details**, **Security**, **Sharing** und **Shortcut**. Ändere im **Recycle Bin** die Darstellung unter **View** oder wähle **Item icons**. Wähle Einträge mit einem Auswahlrechteck, mit Strg oder Umschalt oder mit **Strg+A** aus. **Delete permanently…** und **Empty Recycle Bin** fragen vor dem Löschen nach. Öffne **Control Panel** im Seitenleistenbereich **Windows**. Unterstützte Funktionen erscheinen im Fylr-Design. Andere Systemsteuerungselemente können sich in Windows öffnen.

## Windows-Integration und Dateiauswahl

Aktiviere unter **Settings → Integrations → Windows replacement** die Option **Use Fylr for Windows replacements**. Sie leitet unterstützte Zugriffe auf Ordner und Laufwerke sowie **Win+E** und den Task-Manager zu Fylr um. Windows kann Administratorrechte anfordern. Schalte die Option aus, um diese Zugriffe wiederherzustellen. Ist die Einrichtung unvollständig, schalte die Option für einen neuen Versuch ein oder wähle **Turn off and restore Windows**. Mit **Open Fylr in Windows Default apps** legst du die Standard-App für ZIP-Dateien und Windows-Bibliotheken fest.

Lass Fylr für kompatible Dialoge zum Öffnen, Speichern und Auswählen von Ordnern laufen. Starte Apps neu, die ihren Dialog bereits vor der Aktivierung geladen haben. Während die Dateiauswahl offen ist, kannst du in Fylr weiterarbeiten. Die Dateiauswahl hat eine eigene verstellbare Seitenleiste und eigene Ansichtsoptionen. **Search this PC** durchsucht indizierte Laufwerke. Über **Use Windows picker** übergibst du die Anfrage an den Windows-Dialog. Eigene oder ältere Dialoge können ihre Oberfläche beibehalten.

## Task-Manager und App-Limits

Öffne **Task Manager** in der Seitenleiste oder drücke bei aktiver Integration **Strg+Umschalt+Esc**. Unter **Processes** kannst du die Spaltentrenner verschieben. **Download** und **Upload** zeigen die jeweiligen Datenraten, **TCP** die Anzahl der Verbindungen. Die Messung startet automatisch, falls sie unterstützt wird. Fehlen die Werte nach einer Windows-Berechtigungsabfrage, versuche es mit **Enable network rates** erneut. Unter **App limits** kannst du Limits prüfen oder aufheben. Klicke mit der rechten Maustaste auf einen Prozess, um die verfügbaren CPU-, Arbeitsspeicher- und Netzwerklimits einzustellen.
