# Vhostel

[English](README.md) · [Deutsch](README.de.md)

Lokalny serwer WWW dla Windows: nginx lub Apache, PHP, bazy danych, Redis, Node.js i poczta w jednym programie. Każda strona ma własną wersję PHP, własne ustawienia i adres HTTPS. WordPress, Joomla, Laravel i dowolna inna aplikacja PHP działają obok siebie.

- **PHP od 5.6 do 8.6**, wiele wersji jednocześnie, pobieranych z php.net
- **MariaDB, MySQL, PostgreSQL, MongoDB, Redis, Mailpit, phpMyAdmin i Adminer**, pobierane od producentów
- **Gotowe aplikacje**: WordPress, Drupal, Joomla, PrestaShop, phpBB, Moodle, MediaWiki, Laravel, Symfony i ponad 30 innych albo dowolny pakiet Composera
- **Strony na Node.js** obok tych na PHP: Vite, Next.js, Express albo dowolny program z własnym serwerem, także w **Pythonie** (od 3.8 do 3.15, pobieranym z python.org), z domeną i HTTPS
- **Docker i wszystko, co już działa**: wybierz kontener z listy albo wpisz port, a dostanie domenę z HTTPS
- **Composer** w zestawie: instaluje się z PHP, działa w terminalu każdej strony i jako przyciski w jej ustawieniach
- **Bazy danych**: import, eksport i kopie zapasowe
- **Aktualizacje** PHP, baz i samego programu, także przez wiele linii wersji
- **Udostępnianie strony** w internecie przez ngrok
- **Agent AI** może zarządzać programem przez MCP, z wybranym przez Ciebie poziomem dostępu
- **Standardowe porty zostają wolne**: program używa własnego adresu `127.77.0.1`
- **Małe zużycie pamięci**: PHP usypia, gdy na stronach nie ma ruchu
- **Izolacja stron**: PHP strony czyta i zapisuje pliki tylko w jej katalogu
- Interfejs po polsku, angielsku i niemiecku

## Instalacja

Pobierz instalator z [Releases](https://github.com/Beziworld/vhostel/releases). Zapyta o katalog i pobierze brakujące pakiety Microsoft (Visual C++, WebView2).

Wersje PHP, bazy i ustawienia są w podkatalogu `environment` katalogu programu, więc ich partycję wybierasz w instalatorze. Ścieżka programu może zawierać tylko znaki ASCII, bo PHP dla Windows nie wczytuje rozszerzeń z innych ścieżek. Projekty mogą leżeć w dowolnym miejscu.

## Pierwsza strona

1. Na pulpicie pobierz nginx i PHP.
2. Wybierz **Dodaj stronę** i wskaż katalog projektu. WordPress, Joomla, Laravel i Symfony są rozpoznawane.
3. Dopisz domenę do pliku `hosts` i zaufaj lokalnemu certyfikatowi. Windows za każdym razem zapyta o zgodę.

Bez wpisu w `hosts` strona otwiera się pod własnym adresem IP, widocznym w jej ustawieniach. Aplikacja, która ma domenę zapisaną w konfiguracji, np. WordPress, może mimo to przekierować na domenę.

Aby Windows nie pytał o zgodę przy każdej nowej domenie, włącz lokalny DNS w **Diagnostyce**. Zapyta raz, a kolejne domeny z końcówką `.test` działają od razu, gdy Vhostel jest uruchomiony.

### Katalog strony i root folder

| Ustawienie | Znaczenie | Przykład dla Laravela |
|---|---|---|
| Katalog strony (`path`) | wszystkie pliki projektu | `D:\Projekty\sklep` |
| Root folder (`docroot`) | część widoczna w przeglądarce | `public` |

Root folder musi leżeć wewnątrz katalogu strony. Przy włączonej izolacji, a tak jest domyślnie, PHP strony ma własne procesy, sesje i pliki tymczasowe, a `open_basedir` ogranicza je do katalogu strony. Pole `allow` w pliku strony dodaje kolejne katalogi, a `isolate: false` wyłącza ograniczenie.

Izolacja chroni przed pomyłkami i prostymi atakami, ale nie jest piaskownicą. Programy uruchomione z PHP przez `exec()` mają uprawnienia Twojego konta Windows. Polecenia, które uruchamiasz samodzielnie, np. `vhostel composer`, nie są ograniczone.

## nginx albo Apache

Domyślnie każdą stronę obsługuje nginx. Apache wybierz dla projektu, który używa plików `.htaccess`: w kreatorze albo w ustawieniach strony. nginx zawsze zapewnia adres i HTTPS, więc wszystkie rodzaje stron działają obok siebie:

| `server` | Kto co obsługuje |
|---|---|
| `nginx` | nginx wszystko; `.htaccess` nie jest czytany |
| `apache` | nginx jako reverse proxy, Apache wszystko; działają wszystkie reguły `.htaccess` |
| `nginx+apache` | nginx obrazy, CSS, JS i podobne pliki, Apache resztę; reguły `.htaccess` nie obejmują plików wydawanych przez nginx |

Projekt Apache nie wydaje plików dla Windows, dlatego Vhostel pobiera kompilację Apache Lounge, do której odsyła httpd.apache.org.

## Konfiguracja

Późniejsza warstwa wygrywa. Program nie nadpisuje Twoich plików.

| Warstwa | Plik w `environment` |
|---|---|
| Globalna | `vhostel.yml`, `config/php/php.ini`, `config/nginx/http.conf` |
| Linia PHP | `config/php/8.5.ini` |
| Strona | `sites/<domena>.yml`, `sites/<domena>.php.ini` |
| Usługa | `services/<nazwa>.yml` |
| Szablony nginx | `templates/nginx.conf.tpl`, `templates/site.conf.tpl`, `templates/httpd.conf.tpl` |

```yaml
domain: sklep.test
path: D:\Projekty\sklep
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

Przed zmianą nginx sprawdza nową konfigurację. Gdy jest błędna, działa poprzednia.

PHP zwalnia pamięć po 10 minutach bez ruchu i startuje przy następnym wejściu. Czas zmienisz w oknie ustawień albo polem `phpIdleMinutes` w `vhostel.yml`; wartość `0` oznacza, że PHP działa cały czas.

## Usługi

Każdą usługę można osobno uruchomić, zatrzymać, zrestartować i dodać do autostartu. Zainstalowana usługa może mieć kolejne instancje, każdą z własnym portem i danymi. Bazy nasłuchują tylko na tym komputerze i domyślnie nie mają hasła.

Redis nie ma oficjalnego wydania dla Windows. Vhostel używa Memurai Developer, które poleca redis.io. Jego licencja obejmuje tylko programowanie i testy.

### Import, eksport i kopie

Okno bazy ma zakładkę **Kopie**. Import przyjmuje pliki `.sql`, `.sql.gz` i `.zip`. Przed importem, przywróceniem i usunięciem Vhostel sam tworzy kopię w `environment/backups`.

## Gotowe aplikacje

**Dodaj stronę**, potem **Nowa aplikacja**. Vhostel pobiera aplikację od jej autorów, pobiera potrzebną wersję PHP, tworzy bazę i wypełnia konfigurację tam, gdzie aplikacja na to pozwala. Resztę kończysz w instalatorze aplikacji.

Własne aplikacje opisuje się w `environment/apps/<nazwa>.yml`, w formacie plików z `src/Vhostel.Core/Defaults/apps`.

Strony z XAMPP, Laragon i WampServer dodasz jednym kliknięciem. Ich pliki zostają na miejscu. Bazy trzeba tam wyeksportować i zaimportować tutaj.

## Aktualizacje

| Co | Jak |
|---|---|
| Nowsze wydanie w tej samej linii, np. PHP 8.4.1 do 8.4.9 | **Wersje**, Aktualizacje. Strony zostają w swojej linii: stronie na PHP 7.4 program nie proponuje 8.6 |
| Nowsza linia PHP dla strony | ustawienia strony. Po jednej linii; po każdej Vhostel otwiera stronę główną, a przy błędzie wraca do ostatniej działającej wersji |
| Nowsza linia MariaDB, MySQL lub PostgreSQL | ustawienia usługi. Bazy są eksportowane, wczytywane do pustego serwera w nowej wersji i porównywane. Stary katalog danych zostaje na dysku |
| Vhostel | **Wersje**, Aktualizacje. Instalator uruchamia się tylko wtedy, gdy jego suma SHA-256 zgadza się z opublikowaną |

Pliki danych baz nie są zgodne między liniami wersji, dlatego Vhostel pamięta, która wersja je zapisała, i nie otworzy ich inną linią.

Raz dziennie program pyta producentów o nowsze wersje. Wyłączysz to w ustawieniach albo przez `updateCheck: false`. Nic nie instaluje się samo.

## Diagnostyka

Zakładka **Diagnostyka** sprawdza porty, pakiety Microsoft, wersje PHP, domeny, certyfikat i wolne miejsce. Może też wyłączyć katalogi Vhostela i stron ze skanowania Windows Defender. Duże projekty przyspieszą, ale Defender nie wykryje tam złośliwych plików.

Xdebug włącza się osobno dla każdej strony i czeka na sygnał z rozszerzenia przeglądarki na porcie 9003. Node.js działa jak w nvm, ale bez przełączania całego systemu: każda strona może mieć własną wersję dla terminala i procesów w tle. Bez wyboru decyduje `.nvmrc`, `.node-version` lub `package.json` projektu, potem wersja domyślna, a na końcu Windows. Python działa na tych samych zasadach z plikiem `.python-version`, a pakiety projektu trafiają do jego własnego `.venv`.

## Udostępnianie strony

**Udostępnij** w oknie strony nadaje jej publiczny adres HTTPS. Potrzebne jest bezpłatne konto [ngrok](https://ngrok.com). Token jest zapisywany w postaci zaszyfrowanej dla Twojego konta Windows.

Lokalne adresy na stronach, w przekierowaniach i ciasteczkach są po drodze podmieniane, więc aplikacja z wpisanym na stałe adresem zwykle działa bez zmian. Jednocześnie można udostępniać jedną stronę. phpMyAdmina i Adminera nie da się udostępnić.

## Agent AI (MCP)

Zakładka **Agent AI** pokazuje, jak podłączyć Claude Code, Codex, Claude Desktop, Cursor i VS Code. Dostęp jest wyłączony, dopóki nie wybierzesz poziomu:

| Poziom | Co może agent |
|---|---|
| `read` | stan, konfiguracja, dzienniki, listy baz i kluczy Redis |
| `manage` | także dodawanie stron, zmiana konfiguracji, instalowanie wersji, sterowanie usługami, tworzenie baz |
| `full` | także usuwanie stron, usług i baz, zmiana ustawień globalnych i udostępnianie strony |

Od poziomu `manage` agent może uruchamiać polecenia, bo konfiguracja strony zawiera procesy w tle. Dzienniki i konfiguracja trafiają do dostawcy modelu.

## Terminal

```powershell
vhostel help
vhostel install php 8.4
vhostel import php D:\php84                # katalog lub plik ZIP, który już masz
vhostel site add D:\Projekty\sklep --docroot public
vhostel install mariadb
vhostel db create mariadb sklep
vhostel service add redis --name redis-2
vhostel site server sklep.test apache
vhostel share sklep.test
vhostel composer install                   # z wersją PHP bieżącego projektu
vhostel app install drupal --domain portal.test
vhostel db import mariadb sklep D:\sklep.sql.gz
vhostel update all                         # nowsze wydania w tych samych liniach
vhostel upgrade site sklep.test 8.5        # nowsza linia PHP, krok po kroku
vhostel doctor
```

## Dodawanie wersji

Nowe wersje z obsługiwanych linii pojawiają się same. Nową linię PHP dopisuje się do listy `supported` w `src/Vhostel.Core/Defaults/recipes/php.yml`. Własne przepisy trafiają do `environment/recipes`, a pobieranie z nich wymaga `--trust-source`.

Pliki są sprawdzane sumą SHA-256 wszędzie tam, gdzie producent ją podaje. Starsze wydania PHP z archiwum php.net i nginx jej nie mają, więc ich autentyczność opiera się na HTTPS.

## Budowanie

Potrzebny jest .NET 10 SDK, a do instalatora Inno Setup 6.

```powershell
dotnet test
dotnet run --project src/Vhostel.App
packaging\build-installer.ps1
```

| Projekt | Zadanie |
|---|---|
| `Vhostel.Core` | wersje, konfiguracja, nginx, certyfikaty, nadzór procesów |
| `Vhostel.Cli` | `vhostel.exe`: terminal i program działający w tle |
| `Vhostel.App` | okno i ikona przy zegarze; interfejs w `ui/` (Vue 3, bez kroku budowania) |

Teksty w kodzie są po polsku. Tłumaczenia leżą w `src/Vhostel.Core/Defaults/lang`, a brakujące wskazuje test.

## Licencja

[MIT](LICENSE). Licencje składników: [THIRD-PARTY.pl.md](THIRD-PARTY.pl.md).
