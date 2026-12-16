# Vhostel

[English](README.md) · [Deutsch](README.de.md)

Lokalne środowisko PHP dla Windows. Każda strona ma własną wersję PHP, własne ustawienia i adres HTTPS. WordPress, Joomla, Laravel i dowolna inna aplikacja PHP działają obok siebie.

- **PHP od 5.6 do 8.6**, wiele wersji jednocześnie, pobieranych z php.net
- **MariaDB, MySQL, PostgreSQL, MongoDB, Redis, Mailpit, phpMyAdmin i Adminer**, pobierane od producentów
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

### Katalog strony i root folder

| Ustawienie | Znaczenie | Przykład dla Laravela |
|---|---|---|
| Katalog strony (`path`) | wszystkie pliki projektu | `D:\Projekty\sklep` |
| Root folder (`docroot`) | część widoczna w przeglądarce | `public` |

Root folder musi leżeć wewnątrz katalogu strony. Przy włączonej izolacji, a tak jest domyślnie, PHP strony ma własne procesy, sesje i pliki tymczasowe, a `open_basedir` ogranicza je do katalogu strony. Pole `allow` w pliku strony dodaje kolejne katalogi, a `isolate: false` wyłącza ograniczenie.

Izolacja chroni przed pomyłkami i prostymi atakami, ale nie jest piaskownicą. Programy uruchomione z PHP przez `exec()` mają uprawnienia Twojego konta Windows. Polecenia, które uruchamiasz samodzielnie, np. `vhostel composer`, nie są ograniczone.

## Konfiguracja

Późniejsza warstwa wygrywa. Program nie nadpisuje Twoich plików.

| Warstwa | Plik w `environment` |
|---|---|
| Globalna | `vhostel.yml`, `config/php/php.ini`, `config/nginx/http.conf` |
| Linia PHP | `config/php/8.5.ini` |
| Strona | `sites/<domena>.yml` |
| Usługa | `services/<nazwa>.yml` |
| Szablony nginx | `templates/nginx.conf.tpl`, `templates/site.conf.tpl` |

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

## Terminal

```powershell
vhostel help
vhostel install php 8.4
vhostel import php D:\php84                # katalog lub plik ZIP, który już masz
vhostel site add D:\Projekty\sklep --docroot public
vhostel install mariadb
vhostel db create mariadb sklep
vhostel service add redis --name redis-2
vhostel composer install                   # z wersją PHP bieżącego projektu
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
