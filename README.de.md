# Vhostel

[English](README.md) · [Polski](README.pl.md)

Lokaler Webserver für Windows: nginx oder Apache, PHP, Datenbanken, Redis, Node.js und E-Mail in einem Programm. Jede Website hat ihre eigene PHP-Version, eigene Einstellungen und eine HTTPS-Adresse. WordPress, Joomla, Laravel und jede andere PHP-Anwendung laufen nebeneinander.

- **PHP 5.6 bis 8.6**, viele Versionen gleichzeitig, heruntergeladen von php.net
- **MariaDB, MySQL, PostgreSQL, MongoDB, Redis, Mailpit, phpMyAdmin und Adminer**, heruntergeladen von den Herstellern
- **Fertige Anwendungen**: WordPress, Drupal, Joomla, PrestaShop, phpBB, Moodle, MediaWiki, Laravel, Symfony und über 30 weitere oder ein beliebiges Composer-Paket
- **Node.js-Websites** neben PHP: Vite, Next.js, Express oder jedes andere Programm mit eigenem Server, auch in **Python** (3.8 bis 3.15, heruntergeladen von python.org), mit Domain und HTTPS
- **Docker und alles, was bereits läuft**: Container aus der Liste wählen oder Port eingeben, und er erhält eine Domain mit HTTPS
- **Composer** inbegriffen: wird mit PHP installiert, verfügbar im Terminal jeder Website und als Schaltflächen in ihren Einstellungen
- **Datenbanken**: Import, Export und Sicherungen
- **Aktualisierung** von PHP, Datenbanken und des Programms selbst, auch über mehrere Versionslinien
- **Website im Internet zeigen** über ngrok
- **KI-Agenten** können das Programm über MCP verwalten, mit der von Ihnen gewählten Zugriffsstufe
- **Standardports bleiben frei**: Das Programm verwendet die eigene Adresse `127.77.0.1`
- **Geringer Speicherbedarf**: PHP ruht, wenn es keine Zugriffe auf die Websites gibt
- **Isolierung**: PHP einer Website liest und schreibt Dateien nur in ihrem Verzeichnis
- Oberfläche auf Deutsch, Englisch und Polnisch

## Installation

Laden Sie das Installationsprogramm unter [Releases](https://github.com/Beziworld/vhostel/releases) herunter. Es fragt nach dem Verzeichnis und lädt fehlende Microsoft-Pakete (Visual C++, WebView2).

PHP-Versionen, Datenbanken und Einstellungen liegen im Unterverzeichnis `environment` des Programmverzeichnisses, das Laufwerk wählen Sie also bei der Installation. Der Programmpfad darf nur ASCII-Zeichen enthalten, weil PHP für Windows aus anderen Pfaden keine Erweiterungen lädt. Projekte dürfen überall liegen.

## Erste Website

1. Laden Sie in der Übersicht nginx und PHP herunter.
2. Wählen Sie **Website hinzufügen** und das Projektverzeichnis. WordPress, Joomla, Laravel und Symfony werden erkannt.
3. Tragen Sie die Domain in die `hosts`-Datei ein und vertrauen Sie dem lokalen Zertifikat. Windows fragt jedes Mal nach Erlaubnis.

Ohne Eintrag in `hosts` öffnet sich eine Website unter ihrer eigenen IP-Adresse, die in ihren Einstellungen steht. Eine Anwendung, die ihre Domain in der Konfiguration speichert, etwa WordPress, kann trotzdem auf die Domain umleiten.

Damit Windows nicht bei jeder neuen Domain nachfragt, schalten Sie in der **Diagnose** das lokale DNS ein. Windows fragt einmal, danach funktionieren weitere Domains mit der Endung `.test` sofort, solange Vhostel läuft.

### Website-Verzeichnis und Root-Ordner

| Einstellung | Bedeutung | Beispiel für Laravel |
|---|---|---|
| Website-Verzeichnis (`path`) | alle Dateien des Projekts | `D:\Projekte\shop` |
| Root-Ordner (`docroot`) | der im Browser sichtbare Teil | `public` |

Der Root-Ordner muss im Website-Verzeichnis liegen. Bei aktiver Isolierung, dem Standard, hat PHP der Website eigene Prozesse, Sitzungen und temporäre Dateien, und `open_basedir` beschränkt es auf das Website-Verzeichnis. Das Feld `allow` in der Website-Datei ergänzt weitere Verzeichnisse, `isolate: false` schaltet die Beschränkung ab.

Die Isolierung schützt vor Versehen und einfachen Angriffen, ist aber keine Sandbox. Programme, die PHP mit `exec()` startet, haben die Rechte Ihres Windows-Kontos. Befehle, die Sie selbst ausführen, etwa `vhostel composer`, sind nicht beschränkt.

## nginx oder Apache

Standardmäßig liefert nginx jede Website aus. Wählen Sie Apache für ein Projekt, das `.htaccess`-Dateien verwendet: im Assistenten oder in den Einstellungen der Website. nginx stellt immer Adresse und HTTPS bereit, sodass alle Arten nebeneinander laufen:

| `server` | Wer liefert was |
|---|---|
| `nginx` | nginx alles; `.htaccess` wird nicht gelesen |
| `apache` | nginx als Reverse Proxy, Apache alles; alle `.htaccess`-Regeln wirken |
| `nginx+apache` | nginx Bilder, CSS, JS und ähnliche Dateien, Apache den Rest; `.htaccess`-Regeln gelten nicht für die von nginx gelieferten Dateien |

Das Apache-Projekt veröffentlicht keine Dateien für Windows. Vhostel lädt deshalb den Build von Apache Lounge herunter, auf den httpd.apache.org verweist.

## Konfiguration

Die spätere Ebene gewinnt. Das Programm überschreibt Ihre Dateien nicht.

| Ebene | Datei in `environment` |
|---|---|
| Global | `vhostel.yml`, `config/php/php.ini`, `config/nginx/http.conf` |
| PHP-Linie | `config/php/8.5.ini` |
| Website | `sites/<Domain>.yml`, `sites/<Domain>.php.ini` |
| Dienst | `services/<Name>.yml` |
| nginx-Vorlagen | `templates/nginx.conf.tpl`, `templates/site.conf.tpl`, `templates/httpd.conf.tpl` |

```yaml
domain: shop.test
path: D:\Projekte\shop
docroot: public
php: "8.4"
extensions: [xdebug, -gd]
env:
  APP_ENV: local
ini: |
  memory_limit = 1G
nginx: |
  add_header X-Debug 1;
processes:
  worker:
    command: php artisan queue:work
    copies: 2
    restart: always
```

nginx prüft eine neue Konfiguration, bevor sie verwendet wird. Ist sie fehlerhaft, bleibt die vorherige aktiv.

PHP gibt den Speicher nach 10 Minuten ohne Zugriffe frei und startet beim nächsten Aufruf. Die Zeit ändern Sie in den Einstellungen oder mit `phpIdleMinutes` in `vhostel.yml`; bei `0` läuft PHP dauerhaft.

## Dienste

Jeder Dienst lässt sich einzeln starten, stoppen, neu starten und in den Autostart aufnehmen. Ein installierter Dienst kann weitere Instanzen haben, jede mit eigenem Port und eigenen Daten. Datenbanken sind nur auf diesem Computer erreichbar und haben standardmäßig kein Passwort.

Redis hat keine offizielle Version für Windows. Vhostel verwendet Memurai Developer, das redis.io empfiehlt. Die Lizenz umfasst nur Entwicklung und Tests.

### Import, Export und Sicherungen

Das Fenster einer Datenbank hat den Tab **Kopien**. Der Import nimmt `.sql`, `.sql.gz` und `.zip` an. Vor Import, Wiederherstellung und Löschen legt Vhostel eine Kopie in `environment/backups` an.

## Fertige Anwendungen

**Website hinzufügen**, dann **Neue Anwendung**. Vhostel lädt die Anwendung von ihren Autoren und die benötigte PHP-Version herunter, legt eine Datenbank an und füllt die Konfiguration aus, soweit die Anwendung das zulässt. Den Rest erledigen Sie im Installationsprogramm der Anwendung.

Eigene Anwendungen werden in `environment/apps/<Name>.yml` beschrieben, im Format der Dateien in `src/Vhostel.Core/Defaults/apps`.

Websites aus XAMPP, Laragon und WampServer lassen sich mit einem Klick hinzufügen. Ihre Dateien bleiben an ihrem Ort. Datenbanken müssen dort exportiert und hier importiert werden.

## Aktualisierungen

| Was | Wie |
|---|---|
| Neuere Ausgabe derselben Linie, z. B. PHP 8.4.1 auf 8.4.9 | **Versionen**, Aktualisierungen. Websites bleiben in ihrer Linie: Einer Website mit PHP 7.4 wird nie 8.6 angeboten |
| Neuere PHP-Linie für eine Website | Einstellungen der Website. Linie für Linie; nach jeder öffnet Vhostel die Startseite und kehrt bei einem Fehler zur letzten funktionierenden Version zurück |
| Neuere Linie von MariaDB, MySQL oder PostgreSQL | Einstellungen des Dienstes. Datenbanken werden exportiert, in einen leeren Server der neuen Version geladen und verglichen. Das alte Datenverzeichnis bleibt erhalten |
| Vhostel | **Versionen**, Aktualisierungen. Das Installationsprogramm startet nur, wenn seine SHA-256-Summe mit der veröffentlichten übereinstimmt |

Datendateien von Datenbanken sind zwischen Versionslinien nicht kompatibel. Vhostel merkt sich deshalb, welche Version sie geschrieben hat, und öffnet sie nicht mit einer anderen Linie.

Einmal täglich fragt das Programm die Hersteller nach neueren Versionen. Abschalten lässt sich das in den Einstellungen oder mit `updateCheck: false`. Nichts wird von selbst installiert.

## Diagnose

Die Seite **Diagnose** prüft Ports, Microsoft-Pakete, PHP-Versionen, Domains, das Zertifikat und den freien Speicher. Sie kann auch die Verzeichnisse von Vhostel und der Websites von der Überprüfung durch Windows Defender ausschließen. Große Projekte werden schneller, aber Defender erkennt dort keine schädlichen Dateien.

Xdebug wird für jede Website einzeln eingeschaltet und wartet auf das Signal der Browser-Erweiterung auf Port 9003. Node.js funktioniert wie in nvm, aber ohne das ganze System umzuschalten: Jede Website kann eine eigene Version für Terminal und Hintergrundprozesse haben. Ohne Auswahl entscheidet `.nvmrc`, `.node-version` oder `package.json` des Projekts, danach die Standardversion und zuletzt Windows. Python folgt denselben Regeln mit `.python-version`, und die Pakete eines Projekts liegen in seiner eigenen `.venv`.

## Website freigeben

**Freigeben** im Fenster einer Website gibt ihr eine öffentliche HTTPS-Adresse. Nötig ist ein kostenloses [ngrok](https://ngrok.com)-Konto. Das Token wird für Ihr Windows-Konto verschlüsselt gespeichert.

Lokale Adressen in Seiten, Weiterleitungen und Cookies werden unterwegs ersetzt, daher funktioniert eine Anwendung mit fester Adresse meist ohne Änderungen. Es kann jeweils eine Website freigegeben werden. phpMyAdmin und Adminer lassen sich nicht freigeben.

## KI-Agent (MCP)

Die Seite **KI-Agent** zeigt, wie Sie Claude Code, Codex, Claude Desktop, Cursor und VS Code verbinden. Der Zugriff ist aus, bis Sie eine Stufe wählen:

| Stufe | Was der Agent darf |
|---|---|
| `read` | Status, Konfiguration, Protokolle, Listen der Datenbanken und Redis-Schlüssel |
| `manage` | auch Websites hinzufügen, Konfiguration ändern, Versionen installieren, Dienste steuern, Datenbanken anlegen |
| `full` | auch Websites, Dienste und Datenbanken löschen, globale Einstellungen ändern und eine Website freigeben |

Ab der Stufe `manage` kann der Agent Befehle ausführen, weil die Konfiguration einer Website Hintergrundprozesse enthält. Protokolle und Konfiguration gehen an den Anbieter des Modells.

## Terminal

```powershell
vhostel help
vhostel install php 8.4
vhostel import php D:\php84                # vorhandenes Verzeichnis oder ZIP-Datei
vhostel site add D:\Projekte\shop --docroot public
vhostel install mariadb
vhostel db create mariadb shop
vhostel service add redis --name redis-2
vhostel site server shop.test apache
vhostel share shop.test
vhostel composer install                   # mit der PHP-Version des aktuellen Projekts
vhostel app install drupal --domain portal.test
vhostel db import mariadb shop D:\shop.sql.gz
vhostel update all                         # neuere Ausgaben derselben Linien
vhostel upgrade site shop.test 8.5         # neuere PHP-Linie, schrittweise
vhostel doctor
```

## Versionen hinzufügen

Neue Versionen der unterstützten Linien erscheinen von selbst. Eine neue PHP-Linie wird in die Liste `supported` in `src/Vhostel.Core/Defaults/recipes/php.yml` eingetragen. Eigene Rezepte gehören nach `environment/recipes`; das Herunterladen daraus erfordert `--trust-source`.

Dateien werden mit SHA-256 geprüft, sofern der Hersteller die Prüfsumme nennt. Ältere PHP-Versionen aus dem Archiv von php.net und nginx haben keine, ihre Echtheit beruht daher auf HTTPS.

## Erstellen

Benötigt werden das .NET 10 SDK und für das Installationsprogramm Inno Setup 6.

```powershell
dotnet test
dotnet run --project src/Vhostel.App
packaging\build-installer.ps1
```

| Projekt | Aufgabe |
|---|---|
| `Vhostel.Core` | Versionen, Konfiguration, nginx, Zertifikate, Prozessüberwachung |
| `Vhostel.Cli` | `vhostel.exe`: Terminal und Hintergrundprogramm |
| `Vhostel.App` | Fenster und Symbol neben der Uhr; Oberfläche in `ui/` (Vue 3, ohne Build-Schritt) |

Die Texte im Code sind polnisch. Übersetzungen liegen in `src/Vhostel.Core/Defaults/lang`, fehlende meldet ein Test.

## Lizenz

[MIT](LICENSE). Lizenzen der Komponenten: [THIRD-PARTY.de.md](THIRD-PARTY.de.md).
