# Dziennik zmian

Numery wersji są zgodne z [Semantic Versioning](https://semver.org/lang/pl/).

## [0.7.0] - 2026-12-17

### Dodane

- Strona może przekazywać ruch na dowolny adres i port, więc kontener Dockera, usługa z Kubernetesa albo inny lokalny program dostaje domenę z HTTPS. Porty działających kontenerów wybiera się z listy; także `vhostel site proxy` i `vhostel docker`.
- Dzienniki można wyczyścić: oglądany albo wszystkie, także poleceniem `vhostel logs clear`.

### Zmienione

- Dzienniki nginx, Apache i PHP większe niż 10 MB są odkładane przy starcie programu.

## [0.6.1] - 2026-12-17

### Naprawione

- Pola liczbowe nie pokazują już białych strzałek przeglądarki w ciemnym motywie.

## [0.6.0] - 2026-12-17

### Dodane

- Python od 3.8 do 3.15 pobierany z python.org, wiele wersji obok siebie, wybierany dla każdej strony, przez `.python-version` albo jako domyślny. Pakiety z `requirements.txt` instaluje jeden przycisk, do katalogu `.venv` projektu.
- Numer wersji i sprawdzanie aktualizacji na dole menu.
- Ustawienia strony pokazują, że brakuje pliku startowego i co znaleziono zamiast niego.
- Porty stron (80 i 443) zmienia się w ustawieniach, a phpMyAdmin i Adminer mogą mieć własne porty.

### Zmienione

- Nowa wersja Vhostela jest zauważana w ciągu godziny, a nie doby.

### Naprawione

- phpMyAdmin na PHP 8.6 nie ładuje się już minutami i nie kończy pustą stroną.
- phpMyAdmin ma skonfigurowaną przestrzeń na zakładki, historię i relacje.
- Gdy port zapasowy też jest zajęty, używany jest następny wolny.
- Strona z wyjaśnieniem błędu 403 na Apache poprawnie pokazuje polskie znaki i ma jaśniejszą treść.
- Część tekstów stron z własnym serwerem była zawsze po polsku.

## [0.5.0] - 2026-12-17

### Dodane

- Strony z własnym serwerem: projekty Node.js (Vite, Next.js, Express i inne) oraz dowolny inny program, np. Django, Flask albo FastAPI. Vhostel podpowiada i pilnuje polecenia startowego, wybiera port i dodaje domenę z HTTPS, także dla połączeń WebSocket. Sam Python musi być zainstalowany w Windows albo w katalogu .venv projektu.

### Zmienione

- PHP, phpMyAdmin i Adminer pobierają brakujące nginx i PHP, a usługi od razu startują.
- Końcówkę domen (.test, .local, .lan, .internal) wybiera się w ustawieniach.
- Login i hasło serwera baz są widoczne obok jego adresu.
- Dezinstalator pyta, czy zostawić wszystko, usunąć pobrane składniki, czy usunąć wszystko razem z bazami. Pliki stron zawsze zostają.

### Naprawione

- Katalog bez index.php i index.html pokazuje wyjaśnienie zamiast samego 403.
- phpMyAdmin bez serwera baz wyjaśnia, czego brakuje, zamiast pytać o hasło, a Vhostel proponuje instalację MariaDB.
- Ostrzeżenie o niezaufanym lokalnym HTTPS pojawia się także wtedy, gdy jest tylko phpMyAdmin lub Adminer.
- Powiadomienia pokazują nazwę Vhostel zamiast technicznego identyfikatora.
- Pulpit od razu pokazuje nowo zainstalowaną wersję.
- Odinstalowanie zamyka cały program, razem z ikoną przy zegarze. To samo robi aktualizacja.
- Odinstalowanie usuwa lokalny certyfikat z zaufanych.

## [0.4.0] - 2026-12-17

### Dodane

- Wiele wersji Node.js obok siebie, od linii 10, z wersją domyślną i listą linii LTS na stronie Wersje.
- Wersja Node.js odczytywana z `.nvmrc`, `.node-version` lub `package.json` projektu, z przyciskiem pobierania brakującej.
- Globalne pakiety npm osobne dla każdej linii Node.js, w katalogu programu; aktualizacja ich nie usuwa.
- Polecenia `vhostel node`, `npm` i `npx`, które używają wersji bieżącego projektu.

### Zmienione

- Strona bez własnej wersji Node.js korzysta najpierw z plików projektu i wersji domyślnej, a dopiero potem z wersji z Windows.

## [0.3.0] - 2026-12-17

### Dodane

- Katalog ponad 40 aplikacji instalowanych jednym kliknięciem oraz instalacja dowolnego pakietu Composera.
- Import, eksport i kopie baz danych. Kopia powstaje przed importem, przywróceniem i usunięciem.
- Aktualizacja składników w obrębie ich linii wersji oraz aktualizacja samego Vhostela.
- Przejście strony na nowszą linię PHP krok po kroku, ze sprawdzeniem po każdym kroku i powrotem do ostatniej działającej wersji.
- Przejście MariaDB, MySQL i PostgreSQL na nowszą linię razem ze wszystkimi bazami.
- Composer jako część programu: instaluje się z PHP, aktualizuje jak inne składniki i ma przyciski do zależności strony.
- Własny plik `php.ini` każdej strony, edytowany w jej ustawieniach.
- Diagnostyka portów, pakietów, wersji, domen i certyfikatu.
- Lokalny DNS: nowe domeny działają bez pytania o zgodę administratora.
- Przełącznik Xdebug i wersja Node.js dla każdej strony.
- Dodawanie stron z XAMPP, Laragon i WampServer.
- Wybór domyślnej wersji PHP w ustawieniach.

### Zmienione

- Dodanie nowszej wersji PHP nie zmienia już stron bez własnej wersji.
- Serwer baz nie otwiera plików danych zapisanych przez inną linię wersji.

### Naprawione

- Zmiana wersji PHP działa od razu po zakończeniu polecenia. Wcześniej przez chwilę mogła odpowiadać poprzednia wersja.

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

[0.7.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.7.0
[0.6.1]: https://github.com/Beziworld/vhostel/releases/tag/v0.6.1
[0.6.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.6.0
[0.5.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.5.0
[0.4.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.4.0
[0.3.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.3.0
[0.2.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.2.0
[0.1.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.1.0
