# Dziennik zmian

Numery wersji są zgodne z [Semantic Versioning](https://semver.org/lang/pl/).

## [0.2.0] - 2026-12-16

### Dodane

- Kreator nowej strony: projekt, serwer i PHP, baza i Redis, podsumowanie.
- Apache dla stron z plikami `.htaccess`. Przed nim stoi nginx jako reverse proxy, który może sam wydawać pliki statyczne.
- Baza danych i Redis w ustawieniach strony: tworzenie, przypisanie, dane połączenia, otwieranie w phpMyAdminie i Adminerze.
- Udostępnianie strony w internecie przez ngrok.
- Serwer MCP dla agentów AI z czterema poziomami dostępu.
- Autostart strony: przypisana baza lub Redis startuje z Vhostelem tylko wtedy, gdy potrzebuje jej któraś strona.
- Polecenia `vhostel share`, `vhostel mcp` i `vhostel site server`.

### Naprawione

- Błąd w pliku jednej strony nie blokuje już startu baz i innych usług.
- Błędy i przerwane żądania są zgłaszane, zamiast wyglądać jak sukces.
- Przerwane pierwsze uruchomienie serwera baz nie zostawia już uszkodzonych danych.
- Zmiana czasu bezczynności PHP nie przerywa pracy stron, a proces PHP po awarii wraca po przeładowaniu.
- Pełny dysk lub zablokowany plik dziennika nie zatrzymuje już działającej usługi.

## [0.1.0] - 2026-12-16

Pierwsze wydanie publiczne.

### Strony i PHP

- PHP od 5.6 do 8.6, wiele wersji jednocześnie, inna dla każdej strony.
- Własna konfiguracja php.ini, rozszerzeń, nginx i zmiennych środowiskowych dla każdej strony.
- Osobny wybór katalogu strony i root folderu.
- Izolacja stron: PHP każdej z nich ma własne procesy i sesje, a pliki widzi tylko w jej katalogu.
- Rozpoznawanie WordPressa, Joomli, Laravela i Symfony. Każdy inny projekt PHP też zadziała.
- Adresy lokalne z HTTPS i własnym certyfikatem, a bez wpisu w pliku hosts własny adres IP strony.
- Procesy w tle dla stron, na przykład kolejki Laravela, wznawiane po awarii.

### Usługi

- Bazy danych: MariaDB, MySQL, PostgreSQL i MongoDB, także kilka wersji i instancji obok siebie.
- Tworzenie i usuwanie baz MariaDB, MySQL i PostgreSQL z poziomu programu oraz otwieranie ich w phpMyAdmin i Adminerze.
- Redis (Memurai Developer): wiele instancji, przegląd kluczy i czyszczenie baz.
- Mailpit, który przechwytuje pocztę wysyłaną z PHP.
- Uruchamianie, zatrzymywanie, restart i autostart dla każdej usługi osobno.

### Program

- Języki: polski, angielski i niemiecki.
- Pobieranie wyłącznie z oficjalnych źródeł, z kontrolą sumy SHA-256 tam, gdzie producent ją podaje.
- Wszystkie wersje i dane w katalogu programu, na wybranej partycji.
- PHP startuje przy pierwszym wejściu na stronę i zwalnia pamięć, gdy na stronach nie ma ruchu.
- Własny adres 127.77.0.1, dzięki czemu standardowe porty zostają wolne dla innych programów.
- Instalator pobierający brakujące pakiety Microsoft.
- Autostart z Windows, ikona stanu przy zegarze i polecenie `vhostel` w terminalu.

[0.2.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.2.0
[0.1.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.1.0
