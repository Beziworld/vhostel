# Änderungen

Die Versionsnummern folgen [Semantic Versioning](https://semver.org/lang/de/).

## [0.4.0] - 2026-12-17

### Neu

- Mehrere Node.js-Versionen nebeneinander, ab Linie 10, mit Standardversion und Liste der LTS-Linien auf der Seite Versionen.
- Node.js-Version aus `.nvmrc`, `.node-version` oder `package.json` eines Projekts, mit Schaltfläche zum Herunterladen einer fehlenden.
- Globale npm-Pakete getrennt für jede Node.js-Linie, im Programmverzeichnis; Aktualisierungen entfernen sie nicht.
- Befehle `vhostel node`, `npm` und `npx`, die die Version des aktuellen Projekts verwenden.

### Geändert

- Eine Website ohne eigene Node.js-Version folgt zuerst den Dateien des Projekts und der Standardversion, erst danach der Version aus Windows.

## [0.3.0] - 2026-12-17

### Neu

- Katalog mit über 40 Anwendungen zur Installation mit einem Klick und Installation beliebiger Composer-Pakete.
- Import, Export und Sicherungen von Datenbanken. Vor Import, Wiederherstellung und Löschen entsteht eine Kopie.
- Aktualisierung der Komponenten innerhalb ihrer Versionslinie und Aktualisierung von Vhostel selbst.
- Schrittweiser Wechsel einer Website auf eine neuere PHP-Linie, mit Prüfung nach jedem Schritt und Rückkehr zur letzten funktionierenden Version.
- Wechsel von MariaDB, MySQL und PostgreSQL auf eine neuere Linie mit allen Datenbanken.
- Composer als Teil des Programms: wird mit PHP installiert, wie andere Komponenten aktualisiert und hat Schaltflächen für die Abhängigkeiten einer Website.
- Eigene `php.ini` für jede Website, bearbeitbar in ihren Einstellungen.
- Diagnose von Ports, Paketen, Versionen, Domains und Zertifikat.
- Lokales DNS: Neue Domains funktionieren ohne Nachfrage nach Administratorrechten.
- Xdebug-Schalter und Node.js-Version für jede Website.
- Hinzufügen von Websites aus XAMPP, Laragon und WampServer.
- Auswahl der Standardversion von PHP in den Einstellungen.

### Geändert

- Eine neu hinzugefügte PHP-Version ändert keine Websites ohne eigene Version mehr.
- Ein Datenbankserver öffnet keine Datendateien einer anderen Versionslinie.

### Behoben

- Ein Wechsel der PHP-Version wirkt sofort nach dem Ende des Befehls. Zuvor konnte kurz noch die alte Version antworten.

## [0.2.0] - 2026-12-16

### Neu

- Assistent für eine neue Website: Projekt, Server und PHP, Datenbank und Redis, Zusammenfassung.
- Apache für Websites mit `.htaccess`-Dateien. Davor steht nginx als Reverse Proxy, der statische Dateien selbst liefern kann.
- Datenbank und Redis in den Einstellungen einer Website: anlegen, zuordnen, Verbindungsdaten, Öffnen in phpMyAdmin und Adminer.
- Freigeben einer Website im Internet über ngrok.
- MCP-Server für KI-Agenten mit vier Zugriffsstufen.
- Autostart der Website: Eine zugeordnete Datenbank oder Redis startet mit Vhostel nur, wenn eine Website sie braucht.
- Befehle `vhostel share`, `vhostel mcp` und `vhostel site server`.

### Behoben

- Ein Fehler in der Datei einer Website verhindert nicht mehr den Start von Datenbanken und anderen Diensten.
- Fehler und abgebrochene Anfragen werden gemeldet, statt wie ein Erfolg auszusehen.
- Ein unterbrochener erster Start eines Datenbankservers hinterlässt keine unbrauchbaren Daten mehr.
- Eine geänderte PHP-Leerlaufzeit unterbricht die Websites nicht mehr, und ein ausgefallener PHP-Prozess kehrt nach dem Neuladen zurück.
- Eine volle Festplatte oder eine gesperrte Protokolldatei blockiert keinen laufenden Dienst mehr.

## [0.1.0] - 2026-12-16

Erste öffentliche Version.

### Websites und PHP

- PHP 5.6 bis 8.6, viele Versionen gleichzeitig, für jede Website eine andere.
- Eigene php.ini-Konfiguration, Erweiterungen, nginx-Direktiven und Umgebungsvariablen für jede Website.
- Getrennte Wahl von Website-Verzeichnis und Root-Ordner.
- Isolierung: PHP jeder Website hat eigene Prozesse und Sitzungen und sieht Dateien nur in ihrem Verzeichnis.
- Erkennt WordPress, Joomla, Laravel und Symfony. Jedes andere PHP-Projekt funktioniert ebenfalls.
- Lokale Adressen mit HTTPS und lokalem Zertifikat, ohne Eintrag in der hosts-Datei eine eigene IP-Adresse der Website.
- Hintergrundprozesse für Websites, etwa Laravel-Warteschlangen, mit Neustart nach einem Absturz.

### Dienste

- Datenbanken: MariaDB, MySQL, PostgreSQL und MongoDB, auch mehrere Versionen und Instanzen nebeneinander.
- Anlegen und Entfernen von MariaDB-, MySQL- und PostgreSQL-Datenbanken im Programm und Öffnen in phpMyAdmin und Adminer.
- Redis (Memurai Developer): mehrere Instanzen, Anzeige der Schlüssel und Leeren von Datenbanken.
- Mailpit, das von PHP gesendete E-Mails abfängt.
- Start, Stopp, Neustart und Autostart für jeden Dienst einzeln.

### Programm

- Sprachen: Deutsch, Englisch und Polnisch.
- Downloads nur aus offiziellen Quellen, mit SHA-256-Prüfung, sofern der Hersteller die Prüfsumme nennt.
- Alle Versionen und Daten im Programmverzeichnis, auf dem gewählten Laufwerk.
- PHP startet beim ersten Aufruf einer Website und gibt den Speicher frei, wenn es keine Zugriffe gibt.
- Eigene Adresse 127.77.0.1, dadurch bleiben die Standardports für andere Programme frei.
- Installationsprogramm, das fehlende Microsoft-Pakete herunterlädt.
- Autostart mit Windows, Statussymbol neben der Uhr und der Befehl `vhostel` im Terminal.

[0.4.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.4.0
[0.3.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.3.0
[0.2.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.2.0
[0.1.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.1.0
