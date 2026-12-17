# Changelog

Version numbers follow [Semantic Versioning](https://semver.org/).

## [0.7.0] - 2026-12-17

### Added

- A site can forward traffic to any address and port, so a Docker container, a Kubernetes service or another local program gets a domain with HTTPS. Ports of running containers are picked from a list; also `vhostel site proxy` and `vhostel docker`.
- Logs can be cleared: the one being viewed or all of them, also with `vhostel logs clear`.

### Changed

- Logs of nginx, Apache and PHP larger than 10 MB are set aside when the program starts.

## [0.6.1] - 2026-12-17

### Fixed

- Number fields no longer show white arrows of the browser in the dark theme.

## [0.6.0] - 2026-12-17

### Added

- Python 3.8 to 3.15 downloaded from python.org, several versions side by side, chosen for every site, by `.python-version` or as the default one. Packages from `requirements.txt` are installed into the `.venv` of the project with one button.
- Version number and a check for updates at the bottom of the menu.
- Settings of a site show that its start page is missing and which pages were found instead.
- Ports of sites (80 and 443) are changed in the settings, and phpMyAdmin and Adminer can have their own ports.

### Changed

- New versions of Vhostel are noticed within an hour instead of a day.

### Fixed

- phpMyAdmin on PHP 8.6 no longer loads for minutes and ends with an empty page.
- phpMyAdmin has its storage of bookmarks, history and relations configured.
- When the spare port is taken as well, the next free one is used.
- The page explaining error 403 on Apache shows national characters correctly and is worded more clearly.
- Some texts of sites with their own server were always in Polish.

## [0.5.0] - 2026-12-17

### Added

- Sites with their own server: Node.js projects (Vite, Next.js, Express and others) and any other program, such as Django, Flask or FastAPI. Vhostel suggests and supervises the start command, chooses the port and adds the domain with HTTPS, also for WebSocket connections. Python itself has to be installed in Windows or in the .venv directory of the project.

### Changed

- PHP, phpMyAdmin and Adminer download nginx and PHP when they are missing, and the services start at once.
- The ending of domains (.test, .local, .lan, .internal) is chosen in the settings.
- The login and password of a database server are visible next to its address.
- The uninstaller asks whether to keep everything, remove downloaded components or remove everything including databases. Files of sites always stay.

### Fixed

- A directory without index.php or index.html shows an explanation instead of a bare 403.
- phpMyAdmin without a database server explains what is missing instead of asking for a password, and Vhostel offers to install MariaDB.
- The notice about untrusted local HTTPS appears also when only phpMyAdmin or Adminer is installed.
- Notifications show the name Vhostel instead of a technical identifier.
- The dashboard shows a newly installed version at once.
- Uninstalling closes the program completely, including the icon in the notification area. Updating does the same.
- Uninstalling removes the local certificate from the trusted ones.

## [0.4.0] - 2026-12-17

### Added

- Node.js versions side by side, from line 10, with a default one and a list of LTS lines on the Versions page.
- Version of Node.js taken from `.nvmrc`, `.node-version` or `package.json` of a project, with a button that downloads a missing one.
- Global npm packages separate for every Node.js line, kept in the program directory and not removed by updates.
- Commands `vhostel node`, `npm` and `npx`, which use the version of the current project.

### Changed

- A site without its own Node.js version follows the files of its project and the default version before the one from Windows.

## [0.3.0] - 2026-12-17

### Added

- Catalogue of over 40 applications installed with one click, and installation of any Composer package.
- Import, export and backups of databases. A copy is made before importing, restoring and deleting.
- Updates of components within their release line and updates of Vhostel itself.
- Moving a site to a newer PHP line step by step, with a check after each step and a return to the last working version.
- Moving MariaDB, MySQL and PostgreSQL to a newer line together with all databases.
- Composer as a part of the program: installed with PHP, updated like other components, with buttons for the dependencies of a site.
- Own `php.ini` file for every site, edited in its settings.
- Diagnostics of ports, packages, versions, domains and the certificate.
- Local DNS: new domains work without asking for administrator permission.
- Xdebug switch and Node.js version for every site.
- Adding sites from XAMPP, Laragon and WampServer.
- Choice of the default PHP version in the settings.

### Changed

- Adding a newer PHP version no longer changes sites without their own version.
- A database server never opens data files written by another release line.

### Fixed

- A change of PHP version is visible as soon as the command ends; previously the old version could answer for a moment.

## [0.2.0] - 2026-12-16

### Added

- Wizard for a new site: project, server and PHP, database and Redis, summary.
- Apache for sites with `.htaccess` files. nginx stays in front of it as a reverse proxy and can serve static files itself.
- Database and Redis in the settings of a site: create, assign, connection details, opening in phpMyAdmin and Adminer.
- Sharing a site on the internet through ngrok.
- MCP server for AI agents with four access levels.
- Site autostart: an assigned database or Redis starts with Vhostel only when a site that uses it needs it.
- Commands `vhostel share`, `vhostel mcp` and `vhostel site server`.

### Fixed

- A mistake in the file of one site no longer keeps databases and other services from starting.
- Errors and interrupted requests are reported instead of appearing as success.
- An interrupted first start of a database server no longer leaves unusable data behind.
- A changed PHP idle time no longer interrupts sites, and a PHP process that failed comes back after a reload.
- A full disk or a locked log file no longer blocks a running service.

## [0.1.0] - 2026-12-16

First public release.

### Sites and PHP

- PHP 5.6 to 8.6, many versions at once, a different one for every site.
- Own php.ini configuration, extensions, nginx directives and environment variables for every site.
- Separate choice of the site directory and the root folder.
- Site isolation: PHP of every site has its own processes and sessions and sees files only in its directory.
- Recognises WordPress, Joomla, Laravel and Symfony. Any other PHP project works too.
- Local addresses with HTTPS and a local certificate, and an own IP address for a site without a hosts file entry.
- Background processes for sites, such as Laravel queues, restarted after a crash.

### Services

- Databases: MariaDB, MySQL, PostgreSQL and MongoDB, also several versions and instances side by side.
- Creating and removing MariaDB, MySQL and PostgreSQL databases in the program, and opening them in phpMyAdmin and Adminer.
- Redis (Memurai Developer): many instances, key browsing and clearing of databases.
- Mailpit, which catches mail sent by PHP.
- Start, stop, restart and autostart for every service separately.

### Program

- Languages: English, Polish and German.
- Downloads only from official sources, with a SHA-256 check wherever the vendor publishes the checksum.
- All versions and data in the program directory, on the drive of your choice.
- PHP starts on the first visit to a site and frees memory when the sites have no traffic.
- Own address 127.77.0.1, which leaves the standard ports free for other programs.
- Installer that downloads missing Microsoft packages.
- Autostart with Windows, a status icon near the clock and the `vhostel` command in the terminal.

[0.7.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.7.0
[0.6.1]: https://github.com/Beziworld/vhostel/releases/tag/v0.6.1
[0.6.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.6.0
[0.5.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.5.0
[0.4.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.4.0
[0.3.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.3.0
[0.2.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.2.0
[0.1.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.1.0
