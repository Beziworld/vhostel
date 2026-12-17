using System.Diagnostics;
using Vhostel.Core;

namespace Vhostel.Cli;

/** <summary>Maps command line verbs to operations of the core library.</summary> */
internal sealed class Commands
{
    private Home _home = null!;
    private Operations _operations = null!;

    public async Task<int> RunAsync(string[] input)
    {
        var args = input;
        string? root = null;
        if (args is ["--home", var directory, ..])
        {
            root = directory;
            args = args[2..];
        }

        if (args is [] or ["help" or "--help" or "-h"])
        {
            Console.WriteLine(Home.ReadDefault($"help/{Language.Current}.txt"));
            return 0;
        }

        if (args is ["language", var chosen])
        {
            // The settings file created on the first start receives comments in the chosen language.
            Use(chosen);
        }

        _home = new Home(root);
        UseSettings(_home);
        _operations = new Operations(_home);
        switch (args)
        {
            case ["available", var id]:
                await AvailableAsync(id);
                return 0;
            case ["install", var id, .. var rest] when rest.Length <= 1 || rest is [_, "--trust-source"]:
                await InstallAsync(id, rest.FirstOrDefault(item => item != "--trust-source") ?? "", rest.Contains("--trust-source"));
                return 0;
            case ["import", var id, var path]:
                var imported = await _operations.ImportAsync(Recipe(id), path);
                Print($"Dodano {imported.Id} {imported.Version} z {imported.Directory}");
                return 0;
            case ["uninstall", var id, var version]:
                return Uninstall(id, version);
            case ["list"]:
                foreach (var runtime in new RuntimeStore(_home).List())
                {
                    Print($"{runtime.Id,-8} {runtime.Version,-10} {(runtime.IsLinked ? Tr("podłączony: ") : "")}{runtime.Directory}");
                }

                return 0;
            case ["site", .. var rest]:
                return await SiteAsync(rest);
            case ["service", .. var rest]:
                return await ServiceAsync(rest);
            case ["db", .. var rest]:
                return await DatabaseAsync(rest);
            case ["app", .. var rest]:
                return await AppAsync(rest);
            case ["update", .. var rest]:
                return await UpdateAsync(rest);
            case ["upgrade", "site" or "service", var name, var line]:
                return await UpgradeAsync(args[1], name, line);
            case ["scan", .. var rest]:
                return await ImportSitesAsync(rest);
            case ["doctor"]:
                return await DiagnoseAsync();
            case ["ports", "phpmyadmin" or "adminer", var port]:
                var current = _home.LoadSettings();
                _operations.SetPorts(current.HttpPort, current.HttpsPort, args[1] == "adminer" ? current.PhpMyAdminPort : Number(port), args[1] == "adminer" ? Number(port) : current.AdminerPort);
                Print($"Zapisano port: {port}.");
                return await ReloadIfRunningAsync();
            case ["ports", var http, var https]:
                var settings = _home.LoadSettings();
                _operations.SetPorts(Number(http), Number(https), settings.PhpMyAdminPort, settings.AdminerPort);
                Print($"Strony używają teraz portów {http} i {https}.");
                return await ReloadIfRunningAsync();
            case ["docker"]:
                return ShowContainers();
            case ["logs", "clear", .. { Length: <= 1 } rest]:
                Print($"Wyczyszczono dzienniki, zwolniono {LogFiles.Clear(_home, rest.FirstOrDefault() ?? "") / 1024} KB.");
                return 0;
            case ["dns", "on" or "off"]:
                _operations.SetDns(args[1] == "on", Environment.ProcessPath!);
                Print(args[1] == "on" ? "Lokalny DNS jest włączony. Nowe domeny nie wymagają już zgody administratora." : "Lokalny DNS jest wyłączony.");
                return await ReloadIfRunningAsync();
            case ["dns", "--elevated", "on" or "off"]:
                _operations.WriteDns(args[2] == "on");
                return 0;
            case ["defender", "on" or "off"]:
                _operations.SetDefender(args[1] == "on", Environment.ProcessPath!);
                Print(args[1] == "on" ? "Katalogi Vhostela i stron są wyłączone ze skanowania." : "Usunięto wyjątki Windows Defender.");
                return 0;
            case ["defender", "--elevated", "on", var accepted]:
                Defender.Apply(_home, accepted);
                return 0;
            case ["defender", "--elevated", "off"]:
                Defender.Clear(_home);
                return 0;
            case ["packages", .. var rest]:
                return await PackagesAsync(rest);
            case ["restart"]:
                await Supervisor.StopAsync(_home);
                return await StartAsync();
            case ["run"]:
                return await Supervisor.ServeAsync(_home, Print);
            case ["run", "--background", "--only", var only]:
                using (var file = new LogFile(Path.Combine(_home.Logs, "vhostel.log")))
                {
                    return await Supervisor.ServeAsync(_home, file.Write, only);
                }

            case ["run", "--background"]:
                using (var file = new LogFile(Path.Combine(_home.Logs, "vhostel.log")))
                {
                    return await Supervisor.ServeAsync(_home, file.Write);
                }

            case ["start"]:
                return await StartAsync();
            case ["stop" or "status" or "reload"]:
                return await ControlAsync(args[0]);
            case ["autostart", "on" or "off"]:
                _operations.SetAutostart(Operations.Autostart with { Services = args[1] == "on" });
                Print(args[1] == "on" ? "Vhostel będzie startował po zalogowaniu." : "Autostart wyłączony.");
                return 0;
            case ["autostart", "remove"]:
                _operations.SetAutostart(new AutostartMode(false, false));
                return 0;
            case ["shutdown"]:
                await Uninstaller.CloseAsync(_home);
                return 0;
            case ["remove-program", "nothing" or "components" or "everything", .. var rest] when rest is [] or ["--silent"]:
                return await UninstallAsync(Enum.Parse<Removal>(args[1], true), rest.Length > 0);
            case ["hosts"]:
                _operations.UpdateHosts(Environment.ProcessPath!);
                Print("Plik hosts jest aktualny.");
                return 0;
            case ["hosts", "clear"]:
                _operations.ClearHosts();
                return 0;
            case ["hosts", "--elevated"]:
                _operations.WriteHosts();
                return 0;
            case ["mcp"]:
                // Standard output carries the protocol only, hence nothing else may be printed here.
                using (var reader = new StreamReader(Console.OpenStandardInput()))
                await using (var writer = new StreamWriter(Console.OpenStandardOutput()) { NewLine = "\n" })
                {
                    await new McpServer(_home, Environment.ProcessPath!).RunAsync(reader, writer);
                }

                return 0;
            case ["mcp", var access]:
                _operations.SetMcp(access);
                Print($"Dostęp dla agenta AI: {access}");
                return 0;
            case ["share", .. var rest]:
                return await ShareAsync(rest);
            case ["language", var code]:
                _operations.SetLanguage(code == "auto" ? "" : code);
                return await ReloadIfRunningAsync();
            case ["trust"]:
                Print("Windows zapyta o zgodę na dodanie certyfikatu Vhostel Local CA.");
                new Certificates(_home).Trust();
                Print("Certyfikat jest zaufany. Firefox może wymagać ponownego uruchomienia.");
                return 0;
            case ["untrust"]:
                new Certificates(_home).Untrust();
                Print("Certyfikat usunięto z zaufanych.");
                return 0;
            case ["php", .. var rest]:
                return Php(rest);
            case ["node" or "python", "default", var version]:
                _operations.SetDefaultTool(args[0], version is "-" or NodeVersions.System ? "" : version);
                Print($"Domyślna wersja {(args[0] == "node" ? "Node.js" : "Python")}: {version}.");
                return await ReloadIfRunningAsync();
            case ["node" or "npm" or "npx", .. var rest]:
                return Node(args[0], rest);
            case ["python" or "pip", .. var rest]:
                return Python(args[0] == "pip" ? rest.Prepend("pip").Prepend("-m") : rest);
            case ["composer", .. var rest]:
                return await ComposerAsync(rest);
            default:
                Console.Error.WriteLine(Tr($"Nieznane polecenie: {string.Join(' ', args)}") + "\n");
                Console.WriteLine(Home.ReadDefault($"help/{Language.Current}.txt"));
                return 2;
        }
    }

    private static int Number(string text) => int.TryParse(text, out var number) ? number : throw new VhostelException($"To nie jest numer portu: {text}");

    private static void Print(string text) => Console.WriteLine(Tr(text));

    private static void Print(Message message) => Console.WriteLine(message.ToString());

    private static void PrintResponse(string response) =>
        Console.WriteLine(response.StartsWith(ControlPipe.Warning, StringComparison.Ordinal) ? response[ControlPipe.Warning.Length..] : response);

    private Recipe Recipe(string id)
    {
        var recipes = _home.LoadRecipes();
        return recipes.GetValueOrDefault(id) ?? throw new VhostelException($"Nieznany składnik {id}. Dostępne: {string.Join(", ", recipes.Keys)}");
    }

    private async Task AvailableAsync(string id)
    {
        var store = new RuntimeStore(_home);
        var installed = store.List(id).Select(runtime => runtime.Version).ToHashSet();
        var recipe = Recipe(id);
        var offers = await store.AvailableAsync(recipe);
        foreach (var line in offers.GroupBy(offer => recipe.Line(offer.Version)))
        {
            var latest = line.First();
            var mark = line.Any(offer => installed.Contains(offer.Version)) ? Tr("zainstalowana") : "";
            Print($"{line.Key,-6} najnowsza {latest.Version,-9} wydań: {line.Count(),-4} {mark}");
        }
    }

    private async Task InstallAsync(string id, string version, bool trustSource)
    {
        var recipe = Recipe(id);
        if (!recipe.BuiltIn && !trustSource)
        {
            throw new VhostelException($"Przepis {id} pochodzi z Twojego katalogu i pobiera pliki z: {string.Join(", ", recipe.Sources.Select(s => s.Url))}. Jeśli ufasz temu źródłu, użyj: vhostel install {id} <wersja> --trust-source");
        }

        if (recipe.Notice != "")
        {
            Print(recipe.Notice);
        }

        var runtime = await _operations.InstallAsync(recipe, version, Print);
        Print($"Gotowe: {runtime.Id} {runtime.Version} w {runtime.Directory}");
        await ReloadIfRunningAsync();
    }

    private int Uninstall(string id, string version)
    {
        var runtime = new RuntimeStore(_home).List(id).FirstOrDefault(item => item.Version == version)
            ?? throw new VhostelException($"Wersja {id} {version} nie jest zainstalowana. Podaj pełny numer.");
        _operations.Uninstall(runtime);
        Print(runtime.IsLinked ? Tr($"Odłączono {id} {version}. Katalog {runtime.Directory} pozostał.") : Tr($"Usunięto {id} {version}."));
        return 0;
    }

    private async Task<int> ServiceAsync(string[] args)
    {
        switch (args)
        {
            case ["list"]:
                foreach (var service in _home.LoadServices())
                {
                    Print($"{service.Name,-20} {service.Component,-12} {(service.Version == "" ? Tr("najnowsza") : service.Version),-10} autostart: {(service.Autostart ? Tr("tak") : Tr("nie"))}");
                }

                return 0;
            case ["add", var component, .. var options]:
                var values = Options(options, "--name", "--version", "--port");
                var port = values.GetValueOrDefault("--port", "0");
                var added = _operations.AddService(Recipe(component), values.GetValueOrDefault("--name", ""), values.GetValueOrDefault("--version", ""),
                    int.TryParse(port, out var number) ? number : throw new VhostelException($"Nieprawidłowy port {port}."));
                Print($"Dodano usługę {added.Name} na porcie {added.Port}.");
                return await ReloadIfRunningAsync();
            case ["start" or "stop" or "restart", var name]:
                Print(await Supervisor.ControlAsync(_home, Environment.ProcessPath!, args[0], name));
                return 0;
            case ["autostart", var name, "on" or "off"]:
                _operations.SetServiceAutostart(name, args[2] == "on");
                Print($"{name}: autostart {(args[2] == "on" ? Tr("włączony") : Tr("wyłączony"))}.");
                return 0;
            case ["edit", var name]:
                Process.Start(new ProcessStartInfo("notepad.exe", [_operations.ExistingService(name)]));
                Print("Po zapisaniu zmian użyj: vhostel reload");
                return 0;
            case ["remove", var name]:
                _operations.RemoveService(name);
                Print($"Usunięto usługę {name}. Dane pozostały w {Path.Combine(_home.Data, name)}");
                return await ReloadIfRunningAsync();
            default:
                throw new VhostelException("Użycie: vhostel service list/add/start/stop/restart/autostart/edit/remove");
        }
    }

    private async Task<int> DatabaseAsync(string[] args)
    {
        switch (args)
        {
            case ["list", var service]:
                var server = Databases.Running(_home, service);
                foreach (var database in await Databases.ListAsync(_home, server))
                {
                    var size = server.Scheme == "redis" ? Tr($"klucze: {database.Items}") : $"{database.Bytes / 1024.0 / 1024.0:F1} MB";
                    Console.WriteLine($"{database.Name,-40} {size}");
                }

                return 0;
            case ["create", var service, var name]:
                await Databases.CreateAsync(_home, Databases.Running(_home, service), name);
                Print($"Utworzono bazę {name}.");
                return 0;
            case ["drop", var service, var name, "--yes"]:
                PrintBackup(await Backups.DropAsync(_home, Databases.Running(_home, service), name));
                Print($"Usunięto bazę {name}.");
                return 0;
            case ["export", var service, var name, var file]:
                await Backups.ExportAsync(_home, Databases.Running(_home, service), name, Path.GetFullPath(file));
                Print($"Zapisano bazę {name} w pliku {Path.GetFullPath(file)}.");
                return 0;
            case ["import", var service, var name, var file]:
                PrintBackup(await Backups.ImportAsync(_home, Databases.Running(_home, service), name, Path.GetFullPath(file)));
                Print($"Zaimportowano plik do bazy {name}.");
                return 0;
            case ["backup", var service, var name]:
                Print($"Utworzono kopię {(await Backups.CreateAsync(_home, Databases.Running(_home, service), name)).File}.");
                return 0;
            case ["backups", var service, var name]:
                foreach (var backup in Backups.List(_home, service, name))
                {
                    Console.WriteLine($"{backup.File,-36} {backup.Bytes / 1024.0 / 1024.0:F1} MB");
                }

                return 0;
            case ["restore", var service, var name, var file, "--yes"]:
                PrintBackup(await Backups.RestoreAsync(_home, Databases.Running(_home, service), name, file));
                Print($"Przywrócono bazę {name}.");
                return 0;
            default:
                throw new VhostelException("Użycie: vhostel db list/create/drop/export/import/backup/backups/restore. Szczegóły pokaże: vhostel help");
        }
    }

    private static void PrintBackup(Backup? backup)
    {
        if (backup is not null)
        {
            Print($"Poprzednia zawartość bazy jest w kopii {backup.File}.");
        }
    }

    private async Task<int> AppAsync(string[] args)
    {
        switch (args)
        {
            case ["list"]:
                foreach (var app in _home.LoadApps().Values.OrderBy(app => app.Category).ThenBy(app => app.Id))
                {
                    Print($"{app.Category,-10} {app.Id,-14} PHP {app.Php}+  {Tr(app.Description)}");
                }

                return 0;
            case ["versions", var id]:
                foreach (var offer in await new RuntimeStore(_home).AvailableAsync(AppCatalog.Find(_home, id).AsRecipe()))
                {
                    Console.WriteLine($"{offer.Version,-14} {offer.Url}");
                }

                return 0;
            case ["install", var id, .. var options]:
                var values = Options(options, "--domain", "--path", "--php", "--version", "--database");
                var isPackage = id.Contains('/');
                var name = isPackage ? id.Split('/', ':')[1] : id;
                var domain = values.GetValueOrDefault("--domain") ?? $"{name.Replace('_', '-').Replace('.', '-')}.{_home.LoadSettings().Tld}";
                var result = await new AppCatalog(_home, Environment.ProcessPath!, Print).InstallAsync(
                    new AppRequest(isPackage ? "" : id, values.GetValueOrDefault("--path") ?? AppCatalog.SuggestPath(_home, domain), domain)
                    {
                        Package = isPackage ? id : "", Php = values.GetValueOrDefault("--php", ""), Version = values.GetValueOrDefault("--version", ""), DatabaseServer = values.GetValueOrDefault("--database", ""),
                    });
                result.Warnings.ForEach(Print);
                Print($"Zainstalowano {name}: {result.Domain}, katalog {result.Path}, PHP {result.Php}");
                if (result.Database is { } server)
                {
                    Print($"Baza danych: {result.DatabaseName}, serwer {server.Address}:{server.Port}, użytkownik {(server.Scheme == "mysql" ? "root" : "postgres")}");
                }

                return await ReloadIfRunningAsync();
            default:
                throw new VhostelException("Użycie: vhostel app list, vhostel app install <id lub pakiet Composera> [--domain d] [--path k] [--php 8.5] [--version w] [--database usługa|-]");
        }
    }

    private async Task<int> UpdateAsync(string[] args)
    {
        var updates = new Updates(_home, Environment.ProcessPath!);
        var report = await updates.CheckAsync(true);
        if (report.ProgramFailure != "")
        {
            Print($"Nie sprawdzono: Vhostel: {report.ProgramFailure}");
        }

        foreach (var failure in report.Failures)
        {
            Print($"Nie sprawdzono: {failure}");
        }

        switch (args)
        {
            case []:
                foreach (var item in report.Components)
                {
                    Print($"{item.Component,-12} {item.Installed} -> {item.Available}");
                }

                if (report.Program is { } available)
                {
                    Print($"Vhostel {Updates.Current} -> {available.Version}");
                }
                else if (report.Components.Count == 0)
                {
                    Print("Wszystko jest aktualne.");
                }

                return 0;
            case ["self"]:
                await updates.InstallProgramAsync(Print);
                return 0;
            case ["all"] or [_]:
                foreach (var item in report.Components.Where(item => args[0] == "all" || item.Component == args[0]))
                {
                    Print($"{item.Component,-12} {item.Installed} -> {item.Available}");
                    (await updates.ApplyAsync(item, Print)).ForEach(Print);
                }

                return 0;
            default:
                throw new VhostelException("Użycie: vhostel update [<składnik>|all|self]");
        }
    }

    private async Task<int> UpgradeAsync(string kind, string name, string line)
    {
        var upgrades = new Upgrades(_home, Environment.ProcessPath!, Print);
        var result = await (kind == "site" ? upgrades.UpgradeSiteAsync(name, line) : upgrades.UpgradeServiceAsync(name, line));
        Print($"{name}: {result.Reached}");
        result.Notes.ForEach(Print);
        if (result.Failure != "")
        {
            throw new VhostelException($"Zatrzymano na ostatniej działającej wersji. {result.Failure}");
        }

        return 0;
    }

    private async Task<int> ImportSitesAsync(string[] args)
    {
        var add = args.Contains("--add");
        var folders = args.Where(item => item != "--add").ToList();
        var found = SiteImport.Find(_home, folders.Count > 0 ? folders : SiteImport.Locate());
        foreach (var site in found)
        {
            if (add)
            {
                _operations.AddSite(site.Path, site.Domain, docroot: site.Docroot, server: site.Server);
            }

            Print($"{site.Source,-10} {site.Domain,-30} {site.Path} ({site.Docroot})");
        }

        Print(add ? "Dodano powyższe strony. Ich pliki pozostały na miejscu." : "Aby dodać znalezione strony, użyj: vhostel scan --add");
        return add ? await ReloadIfRunningAsync() : 0;
    }

    private async Task<int> DiagnoseAsync()
    {
        var items = await Diagnostics.RunAsync(_home);
        foreach (var item in items)
        {
            Console.WriteLine($"[{item.Status,-7}] {item.Title}: {item.Detail}");
        }

        return items.Any(item => item.Status == "error") ? 1 : 0;
    }

    private async Task<int> ShareAsync(string[] args)
    {
        switch (args)
        {
            case ["token"]:
                // The token is read from input, because command lines stay in the history of the terminal.
                Print("Wklej token ze strony https://dashboard.ngrok.com/get-started/your-authtoken i naciśnij Enter:");
                Tunnel.SaveToken(_home, Console.ReadLine() ?? "");
                Print("Zapisano token.");
                return 0;
            case ["stop"]:
                PrintResponse(await ControlPipe.RequestAsync(_home, "unshare") ?? Tr("Vhostel nie działa."));
                return 0;
            case [var domain]:
                PrintResponse(await ControlPipe.RequestAsync(_home, "share " + Validation.Domain(domain)) ?? throw new VhostelException("Vhostel nie działa."));
                return 0;
            default:
                throw new VhostelException("Użycie: vhostel share <domena> | stop | token");
        }
    }

    private async Task<int> PackagesAsync(string[] args)
    {
        switch (args)
        {
            case []:
                foreach (var package in SystemPackage.All)
                {
                    Print($"{package.Id,-9} {(package.IsInstalled() ? Tr("jest") : Tr("BRAK")),-5} {package.Name} ({Tr(package.Purpose)})");
                }

                return 0;
            case ["install", .. var ids]:
                var selected = ids.Length == 0 ? SystemPackage.All : [.. ids.Select(SystemPackage.Get)];
                foreach (var package in selected.Where(package => !package.IsInstalled()))
                {
                    Print($"Pobieranie i instalacja: {package.Name}");
                    await package.InstallAsync(_home);
                }

                Print("Pakiety są gotowe.");
                return 0;
            default:
                throw new VhostelException("Użycie: vhostel packages [install [id]]");
        }
    }

    private async Task<int> SiteAsync(string[] args)
    {
        switch (args)
        {
            case ["list"]:
                foreach (var site in _home.LoadSites())
                {
                    if (site.UsesProxy)
                    {
                        Print($"{site.Domain,-30} {"proxy",-13} {(site.Enabled ? "" : Tr("(wyłączona) "))}{site.Proxy}");
                        continue;
                    }

                    Print($"{site.Domain,-30} PHP {(site.Php == "" ? Tr("domyślne") : site.Php),-9} {(site.Enabled ? "" : Tr("(wyłączona) "))}{site.Path}");
                }

                return 0;
            case ["add", var path, .. var options]:
                return await AddSiteAsync(path, options);
            case ["php", var domain, var version]:
                _operations.SetPhp(domain, version);
                Print($"{domain} używa teraz PHP {version}.");
                return await ReloadIfRunningAsync();
            case ["path", var domain, var directory]:
                _operations.SetPath(domain, directory);
                Print($"{domain} korzysta teraz z katalogu {directory}.");
                return await ReloadIfRunningAsync();
            case ["server", var domain, "nginx" or ApacheConfig.Server or ApacheConfig.Hybrid]:
                _operations.SetServer(domain, args[2]);
                Print($"{domain} używa teraz serwera {args[2]}.");
                return await ReloadIfRunningAsync();
            case ["command", var domain, var command]:
                _operations.SetCommand(domain, command, _home.LoadSites().First(site => site.Domain == domain).Port);
                Print($"{domain}: polecenie startowe {command}");
                return await ReloadIfRunningAsync();
            case ["proxy", var domain, var address]:
                if (File.Exists(_home.SiteFile(domain)))
                {
                    _operations.SetProxy(domain, address);
                }
                else
                {
                    _operations.AddProxy(domain, address);
                }

                Print($"{domain} przekazuje ruch do {ProxyTarget.Parse(address)}.");
                if (_operations.MissingHosts().Contains(domain))
                {
                    Print("Domena nie jest jeszcze w pliku hosts. Użyj: vhostel hosts. Do tego czasu strona działa pod adresem IP, który pokaże: vhostel status");
                }

                return await ReloadIfRunningAsync();
            case ["xdebug", var domain, "on" or "off"]:
                await _operations.SetXdebugAsync(domain, args[2] == "on", Print);
                Print($"{domain}: Xdebug {(args[2] == "on" ? Tr("włączony") : Tr("wyłączony"))}.");
                return await ReloadIfRunningAsync();
            case ["node" or "python", var domain, var version]:
                _operations.SetTool(domain, args[0], version switch { "-" => NodeVersions.System, "auto" => "", _ => version });
                Print($"{domain} używa teraz {(args[0] == "node" ? "Node.js" : "Python")} {version}.");
                return await ReloadIfRunningAsync();
            case ["autostart", var domain, "on" or "off"]:
                _operations.SetFlag(domain, "autostart", args[2] == "on");
                Print(args[2] == "on" ? "Usługi i procesy tej strony będą startować z Vhostelem." : "Usługi i procesy tej strony nie będą startować z Vhostelem.");
                return await ReloadIfRunningAsync();
            case ["docroot", var domain, var docroot]:
                _operations.SetDocroot(domain, docroot);
                Print($"{domain} udostępnia teraz katalog {docroot}.");
                return await ReloadIfRunningAsync();
            case ["edit", var domain]:
                Process.Start(new ProcessStartInfo("notepad.exe", [_operations.ExistingSite(domain)]));
                Print("Po zapisaniu zmian użyj: vhostel reload");
                return 0;
            case ["config", var domain]:
                var effective = _operations.EffectiveConfig(domain);
                Print($"=== php.ini ===\n{effective.Ini}\n=== nginx (porty docelowe) ===\n{effective.Nginx}");
                return 0;
            case ["remove", var domain]:
                _operations.RemoveSite(domain);
                if (_operations.StaleHosts().Count > 0)
                {
                    _operations.UpdateHosts(Environment.ProcessPath!);
                }

                Print($"Usunięto {domain}. Pliki projektu pozostały bez zmian.");
                return await ReloadIfRunningAsync();
            default:
                throw new VhostelException("Użycie: vhostel site add/list/php/path/docroot/edit/config/remove");
        }
    }

    private static Dictionary<string, string> Options(string[] input, params string[] known)
    {
        var values = new Dictionary<string, string>();
        for (var index = 0; index < input.Length; index += 2)
        {
            if (!known.Contains(input[index]))
            {
                throw new VhostelException($"Nieznana opcja {input[index]}.");
            }

            values[input[index]] = index + 1 < input.Length ? input[index + 1] : throw new VhostelException($"Opcja {input[index]} wymaga wartości.");
        }

        return values;
    }

    private int ShowContainers()
    {
        var docker = Docker.Status(_home);
        if (docker.State != "ready")
        {
            Print(docker.State == "missing" ? "Nie znaleziono Dockera na tym komputerze." : "Docker jest zainstalowany, ale nie działa. Uruchom Docker Desktop.");
            return 3;
        }

        foreach (var container in docker.Containers)
        {
            Print($"{container.Name,-30} {container.Image,-40} {(container.Ports.Count == 0 ? Tr("bez opublikowanych portów") : string.Join(", ", container.Ports.Select(port => port.Target)))}");
        }

        Print(docker.Containers.Count == 0 ? "Nie działa żaden kontener." : "Domenę nadaje polecenie: vhostel site proxy <domena> <adres>");
        return 0;
    }

    private async Task<int> AddSiteAsync(string path, string[] options)
    {
        var values = Options(options, "--domain", "--php", "--profile", "--docroot", "--server", "--command");
        var plan = _operations.AddSite(path, values.GetValueOrDefault("--domain"), values.GetValueOrDefault("--php"), values.GetValueOrDefault("--profile"), values.GetValueOrDefault("--docroot"), values.GetValueOrDefault("--server", ""), values.GetValueOrDefault("--command", ""));
        var site = plan.Site;
        if (site.UsesCommand)
        {
            Print($"Dodano {site.Domain}: profil {plan.Profile.Id}, polecenie {site.Command}");
        }
        else
        {
            Print($"Dodano {site.Domain}: profil {plan.Profile.Id}, PHP {plan.Pool.Php.Version}");
        }

        Print($"Ustawienia: {_home.SiteFile(site.Domain)}");
        if (site.Server == "" && Plan.RecommendServer(plan.DocumentRoot, plan.Profile.Id) == ApacheConfig.Server)
        {
            Print($"Projekt ma plik .htaccess, którego nginx nie czyta. Apache włączysz przez: vhostel site server {site.Domain} apache");
        }

        if (_operations.MissingHosts().Count > 0)
        {
            Print("Domena nie jest jeszcze w pliku hosts. Użyj: vhostel hosts. Do tego czasu strona działa pod adresem IP, który pokaże: vhostel status");
        }

        return await ReloadIfRunningAsync();
    }

    private async Task<int> StartAsync()
    {
        await Supervisor.StartAsync(_home, Environment.ProcessPath!);
        Print(Tr("Vhostel działa.") + "\n" + await ControlPipe.SendAsync(_home, "status"));
        return 0;
    }

    private async Task<int> ControlAsync(string command)
    {
        var response = await ControlPipe.RequestAsync(_home, command);
        if (response is null)
        {
            Print("Vhostel nie działa.");
            return 3;
        }

        PrintResponse(response);
        return 0;
    }

    /** <summary>Internal command of the uninstaller; the exit code 4 means that some files stayed.</summary> */
    private async Task<int> UninstallAsync(Removal removal, bool silent)
    {
        await Uninstaller.CloseAsync(_home);
        foreach (var problem in Uninstaller.RestoreWindows(_home, silent))
        {
            Console.Error.WriteLine(problem);
        }

        var left = Uninstaller.Remove(_home, removal);
        left.ForEach(Console.Error.WriteLine);
        File.WriteAllText(Uninstaller.Marker, "");
        return left.Count > 0 ? 4 : 0;
    }

    private async Task<int> ReloadIfRunningAsync()
    {
        if (await ControlPipe.RequestAsync(_home, "reload") is not { } response)
        {
            return 0;
        }

        PrintResponse(response);
        return 0;
    }

    /** <summary>Site of the current directory; other directories use default versions and their own .nvmrc.</summary> */
    private SiteConfig CurrentSite()
    {
        var current = Environment.CurrentDirectory + Path.DirectorySeparatorChar;
        return _home.LoadSites()
            .Where(item => !item.UsesProxy && current.StartsWith(Path.TrimEndingDirectorySeparator(item.Path) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .MaxBy(item => item.Path.Length) ?? new SiteConfig { Domain = "default.test", Path = Environment.CurrentDirectory };
    }

    private int Node(string tool, IEnumerable<string> arguments)
    {
        var choice = NodeVersions.Choose(_home.LoadSettings(), new RuntimeStore(_home), CurrentSite());
        if (choice.Missing != "")
        {
            Console.Error.WriteLine(Tr($"Plik {choice.File} wymaga Node.js {choice.Missing}. Pobierz tę wersję: vhostel install node {choice.Missing}"));
        }

        var node = choice.Runtime ?? throw new VhostelException("Dla tego katalogu nie wybrano wersji Node.js z Vhostela. Użyj: vhostel install node 24, a potem: vhostel node default 24");
        var start = new ProcessStartInfo(Path.Combine(node.Directory, "node.exe"), tool == "node" ? arguments : arguments.Prepend(NodeVersions.Script(node, tool))) { UseShellExecute = false };
        foreach (var (key, value) in NodeVersions.Environment(_home, node))
        {
            start.Environment[key] = value;
        }

        start.Environment["PATH"] = string.Join(';', NodeVersions.Directories(_home, node).Append(Environment.GetEnvironmentVariable("PATH")));
        using var process = Process.Start(start)!;
        process.WaitForExit();
        return process.ExitCode;
    }

    /** <summary>Uses the virtual environment of the project when there is one.</summary> */
    private int Python(IEnumerable<string> arguments)
    {
        var site = CurrentSite();
        var choice = PythonVersions.Choose(_home.LoadSettings(), new RuntimeStore(_home), site);
        if (choice.Missing != "")
        {
            Console.Error.WriteLine(Tr($"Plik {choice.File} wymaga Pythona {choice.Missing}. Pobierz tę wersję: vhostel install python {choice.Missing}"));
        }

        var directories = PythonVersions.Directories(site.Path, choice.Runtime).ToList();
        var program = directories.Select(directory => Path.Combine(directory, "python.exe")).FirstOrDefault(File.Exists)
            ?? throw new VhostelException("Dla tego katalogu nie wybrano wersji Pythona z Vhostela. Użyj: vhostel install python 3.14, a potem: vhostel python default 3.14");
        var start = new ProcessStartInfo(program, arguments) { UseShellExecute = false };
        foreach (var (key, value) in PythonVersions.Variables(_home))
        {
            start.Environment[key] = value;
        }

        start.Environment["PATH"] = string.Join(';', directories.Append(Environment.GetEnvironmentVariable("PATH")));
        using var process = Process.Start(start)!;
        process.WaitForExit();
        return process.ExitCode;
    }

    private Pool CurrentPool()
    {
        var site = CurrentSite();
        new Certificates(_home).WriteBundle();
        // Commands typed by the user need tools and caches from outside of the project.
        site.Isolate = false;
        var pool = Plan.BuildPool(_home, _home.LoadSettings(), new RuntimeStore(_home), site);
        pool.WriteIni(_home);
        return pool;
    }

    private int Php(IEnumerable<string> arguments) => RunPhp(CurrentPool(), arguments);

    private async Task<int> ComposerAsync(IEnumerable<string> arguments)
    {
        var pool = CurrentPool();
        return RunPhp(pool, arguments.Prepend((await Composer.EnsureAsync(_home, pool.Php)).File));
    }

    private int RunPhp(Pool pool, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(pool.Php.Directory, "php.exe"), arguments) { UseShellExecute = false };
        foreach (var (key, value) in pool.ProcessEnvironment(_home).Concat(Composer.Environment(_home)))
        {
            start.Environment[key] = value;
        }

        using var process = Process.Start(start)!;
        process.WaitForExit();
        return process.ExitCode;
    }
}
