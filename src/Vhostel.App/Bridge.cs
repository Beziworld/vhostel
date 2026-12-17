using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Vhostel.Core;

namespace Vhostel.App;

/** <summary>Answers requests of the interface. Every request carries an identifier echoed in the response.</summary> */
internal sealed class Bridge(Home home, MainWindow window)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Operations _operations = new(home);

    public static string CommandLineTool => Path.Combine(AppContext.BaseDirectory, "vhostel.exe");

    private sealed record Request(int Id, string Method, JsonElement Args);

    public async Task HandleAsync(string message)
    {
        var request = JsonSerializer.Deserialize<Request>(message, Json)!;
        try
        {
            var result = await Task.Run(() => InvokeAsync(request.Method, request.Args));
            window.Post(JsonSerializer.Serialize(new { id = request.Id, result }, Json));
        }
        catch (MissingPackageException exception)
        {
            // The interface offers the download and repeats the request afterwards.
            window.Post(JsonSerializer.Serialize(new { id = request.Id, error = exception.Message, package = exception.Package.Id }, Json));
        }
        catch (Exception exception)
        {
            // Unexpected failures are shown as well, because the interface has no other way to report them.
            window.Post(JsonSerializer.Serialize(new { id = request.Id, error = exception.Message }, Json));
        }
    }

    private async Task<object?> InvokeAsync(string method, JsonElement args)
    {
        string Text(string name) => args.GetProperty(name).GetString() ?? "";
        string? Optional(string name) => args.TryGetProperty(name, out var value) && value.GetString() is { Length: > 0 } text ? text : null;

        switch (method)
        {
            case "state":
                return await StateAsync();
            case "start":
                await Supervisor.StartAsync(home, CommandLineTool);
                return null;
            case "stop":
                await Supervisor.StopAsync(home);
                return null;
            case "restart":
                await Supervisor.StopAsync(home);
                await Supervisor.StartAsync(home, CommandLineTool);
                return null;
            case "reload":
                return await ReloadAsync();
            case "control":
                return await Supervisor.ControlAsync(home, CommandLineTool, Text("action"), Text("name"));
            case "serviceAutostart":
                _operations.SetServiceAutostart(Text("name"), args.GetProperty("value").GetBoolean());
                return null;
            case "serviceText":
                return File.ReadAllText(_operations.ExistingService(Text("name")));
            case "saveService":
                _operations.SaveService(Text("name"), Text("text"));
                return await ReloadAsync();
            case "removeService":
                _operations.RemoveService(Text("name"));
                return await ReloadAsync();
            case "suggestService":
                var suggestion = Services.Suggest(home, Recipe(Text("component")));
                return new { suggestion.Name, suggestion.Port };
            case "addService":
                var added = _operations.AddService(Recipe(Text("component")), Text("name"), Text("version"), args.GetProperty("port").GetInt32());
                await ReloadAsync();
                await Supervisor.ControlAsync(home, CommandLineTool, "start", added.Name);
                return null;

            case "databases":
                return await Databases.ListAsync(home, Databases.Running(home, Text("service")));
            case "createDatabase":
                await Databases.CreateAsync(home, Databases.Running(home, Text("service")), Text("name"));
                return null;
            case "dropDatabase":
                return await Backups.DropAsync(home, Databases.Running(home, Text("service")), Text("name"));
            case "backups":
                return Backups.List(home, Text("service"), Text("name"));
            case "backupDatabase":
                return await Backups.CreateAsync(home, Databases.Running(home, Text("service")), Text("name"));
            case "restoreDatabase":
                return await Backups.RestoreAsync(home, Databases.Running(home, Text("service")), Text("name"), Text("file"));
            case "removeBackup":
                Backups.Remove(home, Text("service"), Text("name"), Text("file"));
                return null;
            case "exportDatabase":
                if (PickExport(Text("name")) is not { } export)
                {
                    return null;
                }

                await Backups.ExportAsync(home, Databases.Running(home, Text("service")), Text("name"), export);
                return export;
            case "importDatabase":
                if (PickImport() is not { } import)
                {
                    return null;
                }

                await Backups.ImportAsync(home, Databases.Running(home, Text("service")), Text("name"), import);
                return import;

            case "apps":
                return home.LoadApps().Values.Select(app => new { app.Id, app.Name, app.Category, description = Tr(app.Description), app.Homepage, app.Php, app.Database, composer = app.Package != "" });
            case "suggestApp":
                var proposal = Validation.Domain(Text("domain"));
                return AppCatalog.SuggestPath(home, proposal);
            case "installApp":
                return await InstallAppAsync(new AppRequest(Text("app"), Text("path"), Text("domain")) { Package = Text("package"), Php = Text("php"), DatabaseServer = Text("database") });

            case "updates":
                return await new Updates(home, CommandLineTool).CheckAsync(args.GetProperty("force").GetBoolean(), args.GetProperty("program").GetBoolean());
            case "applyUpdate":
                return await ApplyUpdateAsync(Text("component"), Text("installed"));
            case "updateProgram":
                await new Updates(home, CommandLineTool).InstallProgramAsync(text => Log("program", text), percent => Report("program", percent));
                window.Invoke(Application.Exit);
                return null;
            case "upgradePaths":
                return Text("kind") == "site" ? await Upgrade("").SitePathsAsync(Text("name")) : await Upgrade("").ServicePathsAsync(Text("name"));
            case "upgrade":
                return Text("kind") == "site" ? await Upgrade("upgrade").UpgradeSiteAsync(Text("name"), Text("line")) : await Upgrade("upgrade").UpgradeServiceAsync(Text("name"), Text("line"));

            case "diagnose":
                return await Diagnostics.RunAsync(home);
            case "defenderPaths":
                return Defender.Proposed(home);
            case "defender":
                await Task.Run(() => _operations.SetDefender(args.GetProperty("value").GetBoolean(), CommandLineTool));
                return null;
            case "dns":
                await Task.Run(() => _operations.SetDns(args.GetProperty("value").GetBoolean(), CommandLineTool));
                return await ReloadAsync();
            case "foundSites":
                return await Task.Run(() => SiteImport.Find(home, SiteImport.Locate()));
            case "foundSitesIn":
                return PickFolder(Tr("Wskaż katalog XAMPP, Laragon albo WampServer")) is { } installation ? await Task.Run(() => SiteImport.Find(home, [installation])) : null;
            case "importSites":
                foreach (var site in args.GetProperty("sites").EnumerateArray())
                {
                    _operations.AddSite(site.GetProperty("path").GetString()!, site.GetProperty("domain").GetString(), docroot: site.GetProperty("docroot").GetString(), server: site.GetProperty("server").GetString()!);
                }

                return await ReloadAsync();
            case "composer":
                await Task.Run(() => Composer.RunForSiteAsync(home, Site(Text("domain")), Text("command"), Text("package"), text => Log("composer", text)));
                return null;
            case "installComposer":
                return await Composer.EnsureAsync(home, new RuntimeStore(home).Resolve("php", home.LoadSettings().Php));
            case "setXdebug":
                await _operations.SetXdebugAsync(Text("domain"), args.GetProperty("value").GetBoolean(), _ => { });
                return await ReloadAsync();
            case "setCommand":
                _operations.SetCommand(Text("domain"), Text("command"), args.GetProperty("port").GetInt32());
                return await ReloadAsync();
            case "npmInstall":
                await Task.Run(() => AppServer.InstallPackagesAsync(home, Site(Text("domain")), text => Log("npm", text)));
                return await Supervisor.ControlAsync(home, CommandLineTool, "restart", $"{Text("domain")}/{AppServer.ProcessName}");
            case "setTool":
                _operations.SetTool(Text("domain"), Text("tool"), Text("version"));
                return await ReloadAsync();
            case "setDefaultTool":
                _operations.SetDefaultTool(Text("tool"), Text("version"));
                return await ReloadAsync();
            case "toolLines":
                return Text("tool") == PythonVersions.Id ? PythonVersions.Lines(await new RuntimeStore(home).AvailableAsync(Recipe(PythonVersions.Id))) : await NodeVersions.AvailableAsync();
            case "pipInstall":
                await Task.Run(() => PythonVersions.InstallPackagesAsync(home, Site(Text("domain")), text => Log("npm", text)));
                return await Supervisor.ControlAsync(home, CommandLineTool, "restart", $"{Text("domain")}/{AppServer.ProcessName}");
            case "siteData":
                return new { detected = AppSettings.Database(Site(Text("domain")).Path), suggestion = Databases.Suggest(Text("domain")) };
            case "linkDatabase":
                _operations.LinkDatabase(Text("domain"), Text("service"), Text("name"));
                return null;
            case "linkRedis":
                _operations.LinkRedis(Text("domain"), Text("service"), args.GetProperty("database").GetInt32());
                return null;

            case "share":
                return await ControlPipe.RequestAsync(home, "share " + Validation.Domain(Text("domain"))) ?? throw new VhostelException("Vhostel nie działa.");
            case "unshare":
                return await ControlPipe.RequestAsync(home, "unshare");
            case "ngrokToken":
                Tunnel.SaveToken(home, Text("token"));
                return null;
            case "setMcp":
                _operations.SetMcp(Text("access"));
                return null;
            case "redisStatus":
                return await Redis.StatusAsync(Databases.Running(home, Text("service")));
            case "redisKeys":
                return await Redis.KeysAsync(Databases.Running(home, Text("service")), Text("database"), Text("pattern"));
            case "removeRedisKey":
                await Redis.RemoveKeyAsync(Databases.Running(home, Text("service")), Text("database"), Text("key"));
                return null;

            case "installPackage":
                return await InstallPackageAsync(Text("id"));

            case "available":
                return (await new RuntimeStore(home).AvailableAsync(Recipe(Text("component")))).Select(offer => offer.Version);
            case "install":
                return await InstallAsync(Text("component"), Text("version"));
            case "importFolder":
                return PickFolder(Tr($"Wskaż katalog zawierający {Recipe(Text("component")).Detect.File}")) is { } folder ? await ImportAsync(Text("component"), folder) : null;
            case "importZip":
                return PickZip() is { } zip ? await ImportAsync(Text("component"), zip) : null;
            case "uninstall":
                return Uninstall(Text("store"));

            case "pickFolder":
                return PickFolder(Tr("Wskaż katalog strony"));
            case "prepareSite":
                var prepared = _operations.PrepareSite(Text("path"));
                return new { prepared.Site.Domain, profile = prepared.Profile.Id, prepared.Site.Docroot, server = Plan.RecommendServer(prepared.DocumentRoot, prepared.Profile.Id), database = Databases.Suggest(prepared.Site.Domain), prepared.Site.Command };
            case "publicDirectories":
                return Plan.PublicDirectories(Text("path"));
            case "pickDocroot":
                return PickDocroot(Text("path"));
            case "pickPath":
                if (PickFolder(Tr("Wskaż katalog strony")) is not { } selected)
                {
                    return null;
                }

                _operations.SetPath(Text("domain"), selected);
                return await ReloadAsync();
            case "setServer":
                _operations.SetServer(Text("domain"), Text("server"));
                return await ReloadAsync();
            case "setDocroot":
                _operations.SetDocroot(Text("domain"), Text("docroot"));
                return await ReloadAsync();
            case "addSite":
                _operations.AddSite(Text("path"), Text("domain"), Optional("php"), Optional("profile"), Text("docroot"), Text("server"), Text("command"));
                return await ReloadAsync();
            case "addProxy":
                _operations.AddProxy(Text("domain"), Text("address"));
                return await ReloadAsync();
            case "setProxy":
                _operations.SetProxy(Text("domain"), Text("address"));
                return await ReloadAsync();
            case "docker":
                return await Task.Run(() => Docker.Status(home));
            case "setPhp":
                _operations.SetPhp(Text("domain"), Text("version"));
                return await ReloadAsync();
            case "setFlag":
                _operations.SetFlag(Text("domain"), Text("key"), args.GetProperty("value").GetBoolean());
                return await ReloadAsync();
            case "removeSite":
                _operations.RemoveSite(Text("domain"));
                return await ReloadAsync();
            case "siteText":
                return File.ReadAllText(_operations.ExistingSite(Text("domain")));
            case "saveSite":
                _operations.SaveSite(Text("domain"), Text("text"));
                return await ReloadAsync();
            case "siteIni":
                return _operations.SiteIni(Text("domain"));
            case "saveSiteIni":
                await Task.Run(() => _operations.SaveSiteIni(Text("domain"), Text("text")));
                return await ReloadAsync();
            case "effective":
                return _operations.EffectiveConfig(Text("domain"));

            case "settingsText":
                return File.ReadAllText(home.SettingsFile);
            case "saveSettings":
                _operations.SaveSettings(Text("text"));
                return await ReloadAsync();
            case "hosts":
                _operations.UpdateHosts(CommandLineTool);
                return null;
            case "trust":
                new Certificates(home).Trust();
                return null;
            case "autostart":
                _operations.SetAutostart(new AutostartMode(args.GetProperty("services").GetBoolean(), args.GetProperty("tray").GetBoolean()));
                return null;

            case "openSite":
                MainWindow.OpenExternal(Text("url") is var url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
                    ? url
                    : throw new VhostelException("Nieprawidłowy adres strony."));
                return null;
            case "openFolder":
                OpenFolder(Text("domain") is { Length: > 0 } domain ? Site(domain).Path : home.Root);
                return null;
            case "terminal":
                OpenTerminal(Site(Text("domain")));
                return null;

            case "texts":
                return new { language = Language.Current, texts = Texts };
            case "setIdle":
                _operations.SetIdle(int.Parse(Text("minutes")));
                return await ReloadAsync();
            case "setDefaultPhp":
                _operations.SetDefaultPhp(Text("version"));
                return await ReloadAsync();
            case "setPorts":
                _operations.SetPorts(args.GetProperty("http").GetInt32(), args.GetProperty("https").GetInt32(), args.GetProperty("phpmyadmin").GetInt32(), args.GetProperty("adminer").GetInt32());
                return await ReloadAsync();
            case "setTld":
                await Task.Run(() => _operations.SetTld(Text("tld"), CommandLineTool));
                return await ReloadAsync();
            case "setUpdateCheck":
                _operations.SetUpdateCheck(args.GetProperty("value").GetBoolean());
                return null;
            case "setLanguage":
                _operations.SetLanguage(Text("code"));
                window.ApplyLanguage();
                return await ReloadAsync();
            case "about":
                return new
                {
                    version = typeof(Home).Assembly.GetName().Version!.ToString(3),
                    changelog = Localized("CHANGELOG"),
                    components = Localized("THIRD-PARTY"),
                    license = Document("LICENSE"),
                };
            case "logs":
                return Logs().Select(file => new { file.Name, size = file.Length });
            case "clearLogs":
                return LogFiles.Clear(home, Text("name"));
            case "logTail":
                return Tail(Logs().FirstOrDefault(file => file.Name == Text("name")) ?? throw new VhostelException("Nie ma takiego dziennika."));
            default:
                throw new VhostelException($"Nieznana operacja {method}.");
        }
    }

    private static string Localized(string name) => Document(Language.Current == "en" ? $"{name}.md" : $"{name}.{Language.Current}.md");

    private static string Document(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name)).ReplaceLineEndings("\n");

    private async Task<object> StateAsync()
    {
        var response = await ControlPipe.SendAsync(home, "snapshot", wait: false);
        var snapshot = response is null ? null : JsonSerializer.Deserialize<Snapshot>(response);
        var runtimes = new RuntimeStore(home).List()
            .Select(r => new { component = r.Id, r.Version, r.Directory, linked = r.IsLinked, store = r.StoreDirectory });
        var common = new
        {
            home = home.Root, running = snapshot is not null, snapshot, runtimes, autostart = Operations.Autostart, profiles = home.LoadProfiles().Keys,
            packages = SystemPackage.All.Select(package => new { package.Id, package.Name, purpose = Tr(package.Purpose), installed = package.IsInstalled() }),
            version = Updates.Current, components = Components(), composer = Composer.Installed(home).Select(tool => tool.Version),
        };
        try
        {
            var settings = home.LoadSettings();
            var profiles = home.LoadProfiles();
            string Docroot(SiteConfig site) => site.Docroot != "" ? site.Docroot : profiles.GetValueOrDefault(site.Profile)?.Docroot is { Length: > 0 } root ? root : ".";
            var sites = home.LoadSites().Select(site => new { site.Domain, site.Path, site.Php, site.Profile, site.Https, site.Enabled, site.Isolate, site.Autostart, site.Aliases, server = site.Server == "" ? "nginx" : site.Server, site.DatabaseServer, site.Database, site.RedisServer, site.RedisDatabase, site.Xdebug, site.Node, site.Command, site.Port, site.Proxy, packages = site.UsesCommand && (AppServer.NeedsPackages(site.Path) || (site.Profile == "python" && File.Exists(Path.Combine(site.Path, "requirements.txt")) && PythonVersions.Environment(site.Path) is null)), npm = !site.UsesProxy && File.Exists(Path.Combine(site.Path, "package.json")), site.Python, tools = site.UsesProxy ? null : new { node = ToolChoice(settings, site, NodeVersions.Id), python = ToolChoice(settings, site, PythonVersions.Id) }, composer = !site.UsesProxy && File.Exists(Path.Combine(site.Path, "composer.json")), vendor = !site.UsesProxy && Directory.Exists(Path.Combine(site.Path, "vendor")), docroot = Docroot(site), withoutIndex = WithoutIndex(site, Docroot(site)) });
            return new
            {
                common, sites, services = ServiceList(), webAutostart = settings.WebAutostart, missingHosts = _operations.MissingHosts(), staleHosts = _operations.StaleHosts(), trusted = new Certificates(home).IsTrusted(),
                dns = LocalDns.IsRegistered(settings.Address, settings.Tld), settings.Tld, tlds = Validation.LocalTlds, settings.UpdateCheck, defaultPhp = settings.Php, defaults = new { node = settings.Node, python = settings.Python }, settings.Mcp, ngrokToken = Tunnel.HasToken(home), tool = CommandLineTool, settings.PhpIdleMinutes, settings.Address, ports = new { http = settings.HttpPort, https = settings.HttpsPort, phpmyadmin = settings.PhpMyAdminPort, adminer = settings.AdminerPort }, error = (string?)null,
            };
        }
        catch (VhostelException exception)
        {
            // A broken file must not hide the rest of the interface, which is needed to repair it.
            return new { common, sites = Array.Empty<object>(), services = Array.Empty<object>(), webAutostart = true, missingHosts = Array.Empty<string>(), staleHosts = Array.Empty<string>(), trusted = true, dns = false, tld = "test", tlds = Validation.LocalTlds, updateCheck = false, defaultPhp = "", defaults = new { node = "", python = "" }, mcp = "off", ngrokToken = false, tool = CommandLineTool, phpIdleMinutes = 0, address = "", ports = new { http = 80, https = 443, phpmyadmin = 0, adminer = 0 }, error = exception.Message };
        }
    }

    /** <summary>Returns a warning when the configuration was applied only partially.</summary> */
    private async Task<object?> ReloadAsync()
    {
        var response = await ControlPipe.RequestAsync(home, "reload");
        return response is not null && response.StartsWith(ControlPipe.Warning, StringComparison.Ordinal) ? new { warning = response[ControlPipe.Warning.Length..] } : null;
    }

    private async Task<object> InstallAsync(string component, string version)
    {
        var first = new RuntimeStore(home).List("nginx").Count == 0;
        var runtime = await _operations.InstallAsync(Recipe(component), version, _ => { }, percent => Report(component + version, percent));
        if (first && new RuntimeStore(home) is var store && store.List("nginx").Count > 0 && store.List("php").Count > 0)
        {
            // The environment has just become complete; a running supervisor ignores the request to start.
            await Supervisor.StartAsync(home, CommandLineTool);
        }

        await ReloadAsync();
        return new { runtime.Version };
    }

    private async Task<object> ImportAsync(string component, string path)
    {
        var runtime = await _operations.ImportAsync(Recipe(component), path);
        await ReloadAsync();
        return new { runtime.Version };
    }

    private async Task<object?> InstallPackageAsync(string id)
    {
        await SystemPackage.Get(id).InstallAsync(home, percent => Report(id, percent));
        return null;
    }

    private void Report(string key, int percent) =>
        window.Post(JsonSerializer.Serialize(new { @event = "progress", key, percent }, Json));

    /** <summary>Passes a line of output of a long operation to the interface.</summary> */
    private void Log(string key, string text) =>
        window.Post(JsonSerializer.Serialize(new { @event = "log", key, text }, Json));

    private async Task<object> InstallAppAsync(AppRequest request)
    {
        var catalog = new AppCatalog(home, CommandLineTool, text => Log("app", text), percent => Report("app", percent));
        var result = await Task.Run(() => catalog.InstallAsync(request));
        await ReloadAsync();
        return result;
    }

    private async Task<object> ApplyUpdateAsync(string component, string installed)
    {
        var updates = new Updates(home, CommandLineTool);
        var update = (await updates.CheckAsync(false)).Components.Find(item => item.Component == component && item.Installed == installed)
            ?? throw new VhostelException("Ta wersja jest już aktualna.");
        var warnings = await updates.ApplyAsync(update, _ => { }, percent => Report(component + installed, percent));
        return new { warning = warnings.Count == 0 ? null : string.Join('\n', warnings) };
    }

    private Upgrades Upgrade(string key) => new(home, CommandLineTool, text => Log(key, text), percent => Report(key, percent));

    private string? PickExport(string database) => window.Invoke(() =>
    {
        using var dialog = new SaveFileDialog { Title = Tr("Zapisz bazę do pliku"), FileName = database + ".sql", Filter = "SQL|*.sql|SQL (gzip)|*.sql.gz" };
        return dialog.ShowDialog(window) == DialogResult.OK ? dialog.FileName : null;
    });

    private string? PickImport() => window.Invoke(() =>
    {
        using var dialog = new OpenFileDialog { Title = Tr("Wskaż plik SQL"), Filter = "SQL|*.sql;*.sql.gz;*.gz;*.zip" };
        return dialog.ShowDialog(window) == DialogResult.OK ? dialog.FileName : null;
    });

    private object? Uninstall(string store)
    {
        _operations.Uninstall(new RuntimeStore(home).List().FirstOrDefault(item => item.StoreDirectory == store)
            ?? throw new VhostelException("Ta wersja nie jest już zainstalowana."));
        return null;
    }

    /** <summary>Describes everything that can be downloaded apart from PHP and nginx.</summary> */
    private IEnumerable<object> Components() => home.LoadRecipes().Values
        .Where(recipe => recipe.BuiltIn && recipe.Id is not ("php" or "nginx"))
        .Select(recipe => new { recipe.Id, recipe.Name, Description = Tr(recipe.Description), Notice = Tr(recipe.Notice), recipe.LineParts, perLine = recipe.Service?.PerLine ?? false, scheme = recipe.Service?.Scheme ?? "", service = recipe.Service is not null });

    private IEnumerable<object> ServiceList()
    {
        var recipes = home.LoadRecipes();
        var sites = home.LoadSites();
        return home.LoadServices().Select(service => new
        {
            service.Name, service.Component, service.Version, service.Autostart,
            users = Services.Users(service.Name, sites).Select(site => site.Domain),
            starts = Services.StartsAutomatically(service, sites),
            title = recipes.GetValueOrDefault(service.Component)?.Name ?? service.Component,
        }).ToList();
    }

    private Recipe Recipe(string id)
    {
        var recipe = home.LoadRecipes().GetValueOrDefault(id) ?? throw new VhostelException($"Nieznany składnik {id}.");
        return recipe.BuiltIn
            ? recipe
            : throw new VhostelException($"Przepis {id} nie jest wbudowany. Zainstaluj go w terminalu: vhostel install {id} <wersja> --trust-source");
    }

    private SiteConfig Site(string domain) =>
        home.LoadSites().FirstOrDefault(site => site.Domain == domain) ?? throw new VhostelException($"Nie ma strony {domain}.");

    private static void OpenFolder(string path)
    {
        if (!Directory.Exists(path))
        {
            throw new VhostelException($"Katalog nie istnieje: {path}");
        }

        MainWindow.OpenExternal(path);
    }

    /** <summary>A version removed outside of the program must not hide the site, therefore it is shown without a number.</summary> */
    private object ToolChoice(Settings settings, SiteConfig site, string id)
    {
        var environment = id == PythonVersions.Id ? PythonVersions.EnvironmentVersion(site.Path) : "";
        try
        {
            var store = new RuntimeStore(home);
            var choice = id == PythonVersions.Id ? PythonVersions.Choose(settings, store, site) : NodeVersions.Choose(settings, store, site);
            return new { choice.Source, version = choice.Runtime?.Version ?? "", choice.File, choice.Missing, environment };
        }
        catch (VhostelException)
        {
            return new { source = "site", version = "", file = "", missing = id == PythonVersions.Id ? site.Python : site.Node, environment };
        }
    }

    /** <summary>Pages found where a start page is missing, because a typo in its name is the usual reason; null when the site has one.</summary> */
    private static string[]? WithoutIndex(SiteConfig site, string docroot)
    {
        var root = Path.Combine(site.Path, docroot);
        if (!site.UsesPhp || !Directory.Exists(root) || new[] { "index.php", "index.html", "index.htm", ".htaccess" }.Any(name => File.Exists(Path.Combine(root, name))))
        {
            return null;
        }

        try
        {
            return [.. Directory.EnumerateFiles(root).Select(file => Path.GetFileName(file)).Where(name => Path.GetExtension(name).ToLowerInvariant() is ".html" or ".htm" or ".php").Take(3)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void OpenTerminal(SiteConfig site)
    {
        // Commands typed by the user need tools and caches from outside of the project.
        site.Isolate = false;
        var pool = Plan.BuildPool(home, home.LoadSettings(), new RuntimeStore(home), site);
        pool.WriteIni(home);
        var start = new ProcessStartInfo("powershell.exe", "-NoLogo") { UseShellExecute = false, WorkingDirectory = site.Path };
        foreach (var (key, value) in pool.ProcessEnvironment(home).Concat(Composer.Environment(home)))
        {
            start.Environment[key] = value;
        }

        Process.Start(start)?.Dispose();
    }

    private FileInfo[] Logs() =>
        [.. new DirectoryInfo(home.Logs).GetFiles("*.log").Where(file => file.Length > 0).OrderByDescending(file => file.LastWriteTimeUtc)];

    private static string Tail(FileInfo file)
    {
        const int limit = 64 * 1024;
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Seek(-Math.Min(limit, stream.Length), SeekOrigin.End);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private string? PickFolder(string description) => window.Invoke(() =>
    {
        using var dialog = new FolderBrowserDialog { Description = description, UseDescriptionForTitle = true };
        return dialog.ShowDialog(window) == DialogResult.OK ? dialog.SelectedPath : null;
    });

    /** <summary>Returns a directory relative to the project, because settings stay valid after the project is moved.</summary> */
    private string? PickDocroot(string path) => window.Invoke(() =>
    {
        using var dialog = new FolderBrowserDialog { Description = Tr("Wskaż root folder strony"), UseDescriptionForTitle = true, InitialDirectory = path };
        if (dialog.ShowDialog(window) != DialogResult.OK)
        {
            return null;
        }

        var relative = Path.GetRelativePath(path, dialog.SelectedPath).Replace('\\', '/');
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)
            ? throw new VhostelException("Root folder musi leżeć wewnątrz katalogu strony.")
            : relative;
    });

    private string? PickZip() => window.Invoke(() =>
    {
        using var dialog = new OpenFileDialog { Title = Tr("Wskaż plik ZIP"), Filter = Tr("Archiwum ZIP") + "|*.zip" };
        return dialog.ShowDialog(window) == DialogResult.OK ? dialog.FileName : null;
    });
}
