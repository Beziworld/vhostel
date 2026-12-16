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
            case ["composer", .. var rest]:
                return await ComposerAsync(rest);
            default:
                Console.Error.WriteLine(Tr($"Nieznane polecenie: {string.Join(' ', args)}") + "\n");
                Console.WriteLine(Home.ReadDefault($"help/{Language.Current}.txt"));
                return 2;
        }
    }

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
                await Databases.DropAsync(_home, Databases.Running(_home, service), name);
                Print($"Usunięto bazę {name}.");
                return 0;
            default:
                throw new VhostelException("Użycie: vhostel db list <usługa>, create <usługa> <nazwa>, drop <usługa> <nazwa> --yes");
        }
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

    private async Task<int> AddSiteAsync(string path, string[] options)
    {
        var values = Options(options, "--domain", "--php", "--profile", "--docroot", "--server");
        var plan = _operations.AddSite(path, values.GetValueOrDefault("--domain"), values.GetValueOrDefault("--php"), values.GetValueOrDefault("--profile"), values.GetValueOrDefault("--docroot"), values.GetValueOrDefault("--server", ""));
        var site = plan.Site;
        Print($"Dodano {site.Domain}: profil {plan.Profile.Id}, PHP {plan.Pool.Php.Version}");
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

    private async Task<int> ReloadIfRunningAsync()
    {
        if (await ControlPipe.RequestAsync(_home, "reload") is not { } response)
        {
            return 0;
        }

        PrintResponse(response);
        return 0;
    }

    private Pool CurrentPool()
    {
        var current = Environment.CurrentDirectory + Path.DirectorySeparatorChar;
        var site = _home.LoadSites()
            .Where(item => current.StartsWith(Path.TrimEndingDirectorySeparator(item.Path) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .MaxBy(item => item.Path.Length) ?? new SiteConfig { Domain = "default.test" };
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
        // Composer 2.2 is the long-term release for PHP older than 7.2.5.
        var channel = RuntimeStore.ParseVersion(pool.Php.Version) < new Version(7, 2, 5) ? "latest-2.2.x" : "latest-stable";
        var url = $"https://getcomposer.org/download/{channel}/composer.phar";
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(_home.Root, "tools")).FullName, $"composer-{channel}.phar");
        await RuntimeStore.EnsureFileAsync(url, url + ".sha256", file);
        return RunPhp(pool, arguments.Prepend(file));
    }

    private int RunPhp(Pool pool, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(pool.Php.Directory, "php.exe"), arguments) { UseShellExecute = false };
        foreach (var (key, value) in pool.ProcessEnvironment(_home))
        {
            start.Environment[key] = value;
        }

        using var process = Process.Start(start)!;
        process.WaitForExit();
        return process.ExitCode;
    }
}
