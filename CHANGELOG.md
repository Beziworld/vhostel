# Changelog

Version numbers follow [Semantic Versioning](https://semver.org/).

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

[0.2.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.2.0
[0.1.0]: https://github.com/Beziworld/vhostel/releases/tag/v0.1.0
