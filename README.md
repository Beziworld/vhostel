# Vhostel

[Polski](README.pl.md) · [Deutsch](README.de.md)

Local web server for Windows: nginx or Apache, PHP, databases, Redis, Node.js and mail in one program. Every site has its own PHP version, its own settings and an HTTPS address. WordPress, Joomla, Laravel and any other PHP application work side by side.

- **PHP 5.6 to 8.6**, many versions at once, downloaded from php.net
- **MariaDB, MySQL, PostgreSQL, MongoDB, Redis, Mailpit, phpMyAdmin and Adminer**, downloaded from their vendors
- **Ready applications**: WordPress, Drupal, Joomla, PrestaShop, phpBB, Moodle, MediaWiki, Laravel, Symfony and over 30 more, or any Composer package
- **Node.js sites** next to PHP ones: Vite, Next.js, Express or any other program with its own server, including **Python** (3.8 to 3.15, downloaded from python.org), with a domain and HTTPS
- **Docker and anything else that already runs**: pick a container from the list or type a port, and it gets a domain with HTTPS
- **Composer** built in: installed with PHP, available in the terminal of every site and as buttons in its settings
- **Databases**: import, export and backups
- **Updates** of PHP, databases and the program itself, also across several release lines
- **Share a site** on the internet through ngrok
- **AI agents** can manage the program through MCP, with an access level you choose
- **Standard ports stay free**: the program uses its own address `127.77.0.1`
- **Low memory use**: PHP sleeps when the sites have no traffic
- **Site isolation**: PHP of a site reads and writes files only in the site directory
- Interface in English, Polish and German

## Installation

Download the installer from [Releases](https://github.com/Beziworld/vhostel/releases). It asks for the directory and downloads missing Microsoft packages (Visual C++, WebView2).

PHP versions, databases and settings are stored in the `environment` subdirectory of the program directory, so you choose their drive in the installer. The path of the program must contain ASCII characters only, because PHP for Windows does not load extensions from other paths. Projects may be stored anywhere.

## First site

1. On the dashboard download nginx and PHP.
2. Choose **Add site** and point to the project directory. WordPress, Joomla, Laravel and Symfony are recognised.
3. Add the domain to the `hosts` file and trust the local certificate. Windows asks for permission each time.

Without an entry in `hosts` a site opens at its own IP address, shown in its settings. An application that stores its domain in its configuration, such as WordPress, may still redirect to the domain.

To avoid the permission prompt for every new domain, turn on the local DNS in **Diagnostics**. Windows asks once, and later domains ending with `.test` work immediately while Vhostel is running.

### Site directory and root folder

| Setting | Meaning | Laravel example |
|---|---|---|
| Site directory (`path`) | all files of the project | `D:\Projects\shop` |
| Root folder (`docroot`) | the part visible in the browser | `public` |

The root folder must be inside the site directory. With isolation enabled, which is the default, PHP of the site has its own processes, sessions and temporary files, and `open_basedir` limits it to the site directory. Use `allow` in the site file to add directories, or `isolate: false` to turn the limit off.

Isolation protects against mistakes and simple attacks, but it is not a sandbox. Programs started from PHP with `exec()` run with the permissions of your Windows account. Commands that you run yourself, such as `vhostel composer`, are not limited.

## nginx or Apache

nginx serves every site by default. Choose Apache for a project that relies on `.htaccess` files, in the wizard or in the settings of the site. nginx always provides the address and HTTPS, so all kinds of sites run side by side:

| `server` | Who serves what |
|---|---|
| `nginx` | nginx everything; `.htaccess` is not read |
| `apache` | nginx as a reverse proxy, Apache everything; all `.htaccess` rules work |
| `nginx+apache` | nginx images, CSS, JS and similar files, Apache the rest; `.htaccess` rules do not apply to the files served by nginx |

The Apache project does not release files for Windows, so Vhostel downloads the Apache Lounge build, which httpd.apache.org points to.

## Configuration

A later layer wins. The program does not overwrite your files.

| Layer | File in `environment` |
|---|---|
| Global | `vhostel.yml`, `config/php/php.ini`, `config/nginx/http.conf` |
| PHP line | `config/php/8.5.ini` |
| Site | `sites/<domain>.yml`, `sites/<domain>.php.ini` |
| Service | `services/<name>.yml` |
| nginx templates | `templates/nginx.conf.tpl`, `templates/site.conf.tpl`, `templates/httpd.conf.tpl` |

```yaml
domain: shop.test
path: D:\Projects\shop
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

nginx checks a new configuration before it is used. When it has errors, the previous one keeps working.

PHP frees its memory after 10 minutes without traffic and starts again on the next visit. Change the time with `phpIdleMinutes` in `vhostel.yml` or in the settings window; `0` keeps PHP running.

## Services

Every service can be started, stopped, restarted and added to autostart separately. An installed service can have more instances, each with its own port and data. Databases listen only on this computer and have no password by default.

Redis has no official release for Windows. Vhostel uses Memurai Developer, which redis.io recommends. Its license covers development and testing only.

### Import, export and backups

The window of a database has the **Copies** tab. Import accepts `.sql`, `.sql.gz` and `.zip`. Vhostel makes a copy before an import, a restore and a deletion, and stores it in `environment/backups`.

## Ready applications

**Add site**, then **New application**. Vhostel downloads the application from its authors, downloads the PHP version it needs, creates a database and fills in the configuration where the application allows it. The remaining steps are done in the installer of the application.

Own applications are described in `environment/apps/<name>.yml`, in the same format as the files in `src/Vhostel.Core/Defaults/apps`.

Sites of XAMPP, Laragon and WampServer can be added with one click. Their files stay where they are. Databases have to be exported there and imported here.

## Updates

| What | How |
|---|---|
| Newer release in the same line, e.g. PHP 8.4.1 to 8.4.9 | **Versions**, Updates. Sites keep their line: a site on PHP 7.4 is never offered 8.6 |
| Newer PHP line for a site | site settings. One line at a time; after each one Vhostel opens the home page and returns to the last working version when it fails |
| Newer line of MariaDB, MySQL or PostgreSQL | service settings. Databases are exported, loaded into an empty server of the new version and compared. The old data directory stays on disk |
| Vhostel | **Versions**, Updates. The installer is started only when its SHA-256 checksum matches the published one |

Data files of databases are not compatible between release lines, so Vhostel remembers which version wrote them and refuses to open them with another line.

Vendors are asked for newer versions once a day. Turn it off in the settings or with `updateCheck: false`. Nothing is installed by itself.

## Diagnostics

The **Diagnostics** page checks ports, Microsoft packages, PHP versions, domains, the certificate and free space. It can also exclude the directories of Vhostel and of the sites from Windows Defender scanning. This makes large projects faster, but Defender will not detect malicious files there.

Xdebug is turned on separately for every site and listens for the trigger of the browser extension on port 9003. Node.js works like in nvm, but without switching the whole system: every site can have its own version for the terminal and background processes. Without a choice it follows `.nvmrc`, `.node-version` or `package.json` of the project, then the default version, then Windows. Python follows the same rules with `.python-version`, and the packages of a project are kept in its own `.venv`.

## Sharing a site

**Share** in the window of a site gives it a public HTTPS address. It needs a free [ngrok](https://ngrok.com) account. The token is stored encrypted for your Windows account.

Local addresses in pages, redirects and cookies are replaced on the way, so an application with a fixed address usually works without changes. One site can be shared at a time. phpMyAdmin and Adminer cannot be shared.

## AI agent (MCP)

The **AI agent** page shows how to connect Claude Code, Codex, Claude Desktop, Cursor and VS Code. Access is off until you choose a level:

| Level | What the agent may do |
|---|---|
| `read` | status, configuration, logs, lists of databases and Redis keys |
| `manage` | also add sites, change configuration, install versions, control services, create databases |
| `full` | also delete sites, services and databases, change global settings and share a site |

From the level `manage` the agent can run commands, because site configuration contains background processes. Logs and configuration are sent to the provider of the model.

## Terminal

```powershell
vhostel help
vhostel install php 8.4
vhostel import php D:\php84                # a directory or ZIP file that you already have
vhostel site add D:\Projects\shop --docroot public
vhostel install mariadb
vhostel db create mariadb shop
vhostel service add redis --name redis-2
vhostel site server shop.test apache
vhostel share shop.test
vhostel composer install                   # with the PHP version of the current project
vhostel app install drupal --domain portal.test
vhostel db import mariadb shop D:\shop.sql.gz
vhostel update all                         # newer releases in the same lines
vhostel upgrade site shop.test 8.5         # newer PHP line, step by step
vhostel doctor
```

## Adding versions

New versions from the supported lines appear by themselves. A new PHP line is added to the `supported` list in `src/Vhostel.Core/Defaults/recipes/php.yml`. Own recipes go to `environment/recipes`; downloading from them requires `--trust-source`.

Files are checked against SHA-256 wherever the vendor publishes the checksum. Older PHP releases from the php.net archive and nginx have none, so their authenticity relies on HTTPS.

## Building

.NET 10 SDK is required, and Inno Setup 6 for the installer.

```powershell
dotnet test
dotnet run --project src/Vhostel.App
packaging\build-installer.ps1
```

| Project | Purpose |
|---|---|
| `Vhostel.Core` | versions, configuration, nginx, certificates, process supervision |
| `Vhostel.Cli` | `vhostel.exe`: terminal and the background program |
| `Vhostel.App` | window and tray icon; interface in `ui/` (Vue 3, no build step) |

Texts are written in Polish in the code. Translations are in `src/Vhostel.Core/Defaults/lang`, and a test reports missing ones.

## License

[MIT](LICENSE). Licenses of components: [THIRD-PARTY.md](THIRD-PARTY.md).
