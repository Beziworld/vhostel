using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vhostel.Core;

/**
 * <summary>
 * Model Context Protocol server on standard input and output. The client starts it as a child process,
 * therefore no network port is opened. Names and descriptions are read by language models and stay in English.
 * </summary>
 */
public sealed class McpServer(Home home, string commandLineTool)
{
    private const string ReadOnly = "read";
    private const string Manage = "manage";
    private const string Full = "full";
    private const int InvalidRequest = -32600;
    private const int MethodNotFound = -32601;
    private const int InvalidParameters = -32602;
    private const int ParseError = -32700;
    private const int MaxLogLines = 500;

    /** <summary>Access levels in ascending order; every level includes the previous ones.</summary> */
    public static readonly string[] Levels = ["off", ReadOnly, Manage, Full];

    private static readonly string[] Versions = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly Parameter Domain = new("domain", "Domain of the site, for example shop.test");
    private static readonly Parameter Service = new("service", "Name of the service, for example mariadb or redis-2");

    private static readonly Parameter Name = new("name", "Name of the database");
    private static readonly Parameter Kind = new("kind", "site or service");
    private static readonly Parameter Target = new("name", "Domain of the site or name of the service");

    private readonly Operations _operations = new(home);

    private sealed record Parameter(string Name, string Description, bool Required = true, string Type = "string");

    private sealed record Tool(string Name, string Level, string Description, Parameter[] Parameters, Func<JsonElement, Task<object?>> Run);

    /** <summary>Serves requests, one JSON document per line, until the client closes the input.</summary> */
    public async Task RunAsync(TextReader input, TextWriter output)
    {
        while (await input.ReadLineAsync() is { } line)
        {
            if (line.Trim() != "" && await HandleAsync(line) is { } response)
            {
                await output.WriteLineAsync(response);
                await output.FlushAsync();
            }
        }
    }

    /** <summary>Answers one message; notifications return null.</summary> */
    public async Task<string?> HandleAsync(string message)
    {
        JsonElement request;
        try
        {
            request = JsonSerializer.Deserialize<JsonElement>(message);
        }
        catch (JsonException)
        {
            return Error(null, ParseError, "Parse error");
        }

        if (request.ValueKind != JsonValueKind.Object || !request.TryGetProperty("method", out var method) || method.ValueKind != JsonValueKind.String)
        {
            return Error(null, InvalidRequest, "Invalid request");
        }

        if (!request.TryGetProperty("id", out var id))
        {
            return null;
        }

        var parameters = request.TryGetProperty("params", out var value) ? value : default;
        switch (method.GetString())
        {
            case "initialize":
                var wanted = Text(parameters, "protocolVersion");
                return Result(id, new
                {
                    protocolVersion = Versions.Contains(wanted) ? wanted : Versions[0],
                    capabilities = new { tools = new { } },
                    serverInfo = new { name = "vhostel", version = typeof(McpServer).Assembly.GetName().Version!.ToString(3) },
                    instructions = "Manages a local PHP environment on this Windows computer: sites, PHP versions, web servers, databases, Redis and mail. Call status first. Configuration files are validated before they are saved.",
                });
            case "ping":
                return Result(id, new { });
            case "tools/list":
                return Result(id, new { tools = Tools().Where(IsAllowed).Select(Describe) });
            case "tools/call":
                var name = Text(parameters, "name");
                var tool = Tools().FirstOrDefault(item => item.Name == name);
                return tool is null
                    ? Error(id, InvalidParameters, $"Unknown tool: {name}")
                    : Result(id, await CallAsync(tool, parameters.TryGetProperty("arguments", out var arguments) ? arguments : default));
            default:
                return Error(id, MethodNotFound, "Method not found");
        }
    }

    /** <summary>The level is read for every call, so that a change in the window works immediately.</summary> */
    private string Level()
    {
        try
        {
            return home.LoadSettings().Mcp;
        }
        catch (Exception exception) when (exception is VhostelException or IOException or UnauthorizedAccessException)
        {
            return Levels[0];
        }
    }

    private bool IsAllowed(Tool tool) => Array.IndexOf(Levels, tool.Level) <= Array.IndexOf(Levels, Level());

    private static object Describe(Tool tool) => new
    {
        tool.Name,
        tool.Description,
        inputSchema = new
        {
            type = "object",
            properties = tool.Parameters.ToDictionary(item => item.Name, item => new { item.Type, item.Description }),
            required = tool.Parameters.Where(item => item.Required).Select(item => item.Name),
        },
        annotations = new { readOnlyHint = tool.Level == ReadOnly, destructiveHint = tool.Level == Full },
    };

    private async Task<object> CallAsync(Tool tool, JsonElement arguments)
    {
        try
        {
            if (!IsAllowed(tool))
            {
                throw new VhostelException($"Narzędzie {tool.Name} wymaga poziomu dostępu {tool.Level}. Użytkownik zmienia go w zakładce Agent AI.");
            }

            if (tool.Parameters.FirstOrDefault(item => item.Required && !Has(arguments, item.Name)) is { } missing)
            {
                throw new VhostelException($"Brakuje parametru {missing.Name}.");
            }

            var result = await tool.Run(arguments);
            return Content(result as string ?? JsonSerializer.Serialize(result ?? new { ok = true }, Json), false);
        }
        catch (Exception exception)
        {
            return Content(exception.Message, true);
        }
    }

    private static object Content(string text, bool isError) => new { content = new[] { new { type = "text", text } }, isError };

    private static string Result(JsonElement id, object result) => JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result }, Json);

    private static string Error(JsonElement? id, int code, string message) => JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error = new { code, message } }, Json);

    private static bool Has(JsonElement arguments, string name) =>
        arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;

    private static string Text(JsonElement arguments, string name) => Has(arguments, name) ? arguments.GetProperty(name).ToString() : "";

    private static string? Nullable(JsonElement arguments, string name) => Has(arguments, name) ? Text(arguments, name) : null;

    private static int Number(JsonElement arguments, string name, int fallback) => Has(arguments, name) ? int.Parse(Text(arguments, name)) : fallback;

    private static Task<object?> Value(object? value) => Task.FromResult(value);

    private Tool[] Tools() =>
    [
        new("status", ReadOnly, "Returns sites with their addresses, running processes, service connection details, installed versions and problems.", [], async _ => await StatusAsync()),
        new("available_versions", ReadOnly, "Lists versions offered by the vendor of a component.",
            [new("component", "php, nginx, apache, mariadb, mysql, postgresql, mongodb, redis, mailpit, phpmyadmin, adminer or ngrok")],
            async a => (await new RuntimeStore(home).AvailableAsync(Recipe(a))).Select(offer => offer.Version)),
        new("get_site_config", ReadOnly, "Returns the YAML settings of a site. Environment values are hidden at the read level; from the manage level on the text is complete and includes commented examples of all fields.", [Domain],
            a => Value(SiteText(Text(a, "domain")))),
        new("get_effective_config", ReadOnly, "Returns the final php.ini and web server configuration of a site.", [Domain], a => Value(_operations.EffectiveConfig(Text(a, "domain")))),
        new("get_service_config", ReadOnly, "Returns the YAML settings of a service. Passwords are hidden at the read level.", [Service], a => Value(ServiceText(Text(a, "service")))),
        new("get_settings", ReadOnly, "Returns the global settings file vhostel.yml.", [], _ => Value(File.ReadAllText(home.SettingsFile))),
        new("list_logs", ReadOnly, "Lists log files with their sizes.", [], _ => Value(Logs().Select(file => new { file.Name, size = file.Length }))),
        new("read_log", ReadOnly, "Returns the last lines of a log file.",
            [new("name", "File name returned by list_logs"), new("lines", "Number of lines, 100 by default, at most 500", false, "integer")], a => Value(ReadLog(a))),
        new("list_databases", ReadOnly, "Lists databases of a running server; for Redis the numbered databases with key counts.", [Service], async a => await Databases.ListAsync(home, Server(a))),
        new("list_redis_keys", ReadOnly, "Lists up to 200 keys of a Redis database.",
            [Service, new("database", "Database number, 0 by default", false), new("pattern", "Pattern such as cache:*", false)],
            async a => await Redis.KeysAsync(Server(a), Nullable(a, "database") ?? "0", Text(a, "pattern"))),

        new("list_apps", ReadOnly, "Lists applications that can be installed with install_app: CMS, shops, forums, wikis, tools and frameworks.", [],
            _ => Value(home.LoadApps().Values.Select(app => new { app.Id, app.Name, app.Category, minimumPhp = app.Php, app.Database, composerPackage = app.Package }))),
        new("list_backups", ReadOnly, "Lists stored copies of a database, newest first.", [Service, Name], a => Value(Backups.List(home, Text(a, "service"), Text(a, "name")))),
        new("list_docker_containers", ReadOnly, "Lists running Docker containers with their published ports; a target can be passed to set_proxy_site.", [], _ => Value(Docker.Status(home))),
        new("diagnose", ReadOnly, "Checks ports, PHP versions, Windows packages, domain names, certificates and disk space.", [], async _ => await Diagnostics.RunAsync(home)),
        new("check_updates", ReadOnly, "Compares installed versions with those offered by their vendors. Nothing is installed.", [], async _ => await new Updates(home, commandLineTool).CheckAsync(true)),
        new("upgrade_paths", ReadOnly, "Lists newer release lines for a site (PHP) or a database service, with the intermediate steps.", [Kind, Target], async a =>
            Text(a, "kind") == "site" ? await Upgrade().SitePathsAsync(Text(a, "name")) : await Upgrade().ServicePathsAsync(Text(a, "name"))),
        new("find_sites", ReadOnly, "Lists sites of XAMPP, Laragon and WampServer found on this computer that are not added yet.", [], _ => Value(SiteImport.Find(home, SiteImport.Locate()))),

        new("start_environment", Manage, "Starts the supervisor with everything marked for autostart.", [], async _ =>
        {
            await Supervisor.StartAsync(home, commandLineTool);
            return null;
        }),
        new("control_service", Manage, "Starts, stops or restarts a service, a background process of a site, or \"web\" meaning the web servers with PHP.",
            [new("action", "start, stop or restart"), new("name", "Name reported by status, or web")],
            async a => await Supervisor.ControlAsync(home, commandLineTool, Text(a, "action"), Text(a, "name"))),
        new("add_site", Manage, "Adds a site for an existing project directory. Omitted values are detected.",
            [
                new("path", "Absolute path of the project directory"), new("domain", "Domain, for example shop.test", false), new("php", "PHP line or version, for example 8.4", false),
                new("docroot", "Public directory relative to path, for example public", false), new("server", "nginx; apache when the project relies on .htaccess files; nginx+apache when nginx should serve static files in front of Apache", false),
                new("command", "Start command of a project with its own server, for example npm run dev for Node.js or a Python command; it must listen on the port from %PORT%", false),
            ],
            async a =>
            {
                var plan = _operations.AddSite(Text(a, "path"), Nullable(a, "domain"), Nullable(a, "php"), null, Nullable(a, "docroot"), Text(a, "server"), Text(a, "command"));
                return new { plan.Site.Domain, plan.Site.Profile, plan.Site.Docroot, plan.Site.Server, plan.Site.Command, php = plan.Pool.Php.Version, reload = await ReloadAsync() };
            }),
        new("set_proxy_site", Manage, "Gives a domain with HTTPS to a server that already runs, such as a Docker container or a Kubernetes service. Creates the site or changes the target of an existing one.",
            [new("domain", "Domain, for example shop.test"), new("target", "Port or address without a path, for example 3000 or http://127.0.0.1:3000")], async a =>
            {
                if (File.Exists(home.SiteFile(Validation.Domain(Text(a, "domain")))))
                {
                    _operations.SetProxy(Text(a, "domain"), Text(a, "target"));
                }
                else
                {
                    _operations.AddProxy(Text(a, "domain"), Text(a, "target"));
                }

                return await ReloadAsync();
            }),
        new("save_site_config", Manage, "Replaces the YAML settings of a site after validation: server, command, port, php, docroot, extensions, env, ini, nginx, apache, processes, https, enabled, isolate, autostart. Read the current content first.",
            [Domain, new("yaml", "Complete new content")], async a =>
            {
                _operations.SaveSite(Text(a, "domain"), Text(a, "yaml"));
                return await ReloadAsync();
            }),
        new("save_service_config", Manage, "Replaces the YAML settings of a service after validation. Read the current content first.",
            [Service, new("yaml", "Complete new content")], async a =>
            {
                _operations.SaveService(Text(a, "service"), Text(a, "yaml"));
                return await ReloadAsync();
            }),
        new("install_component", Manage, "Downloads a version from its vendor and adds its service. May take several minutes.",
            [new("component", "For example php, mariadb or redis"), new("version", "Line or exact version; the newest by default", false)], async a =>
            {
                var runtime = await _operations.InstallAsync(Recipe(a), Text(a, "version"), _ => { });
                return new { runtime.Id, runtime.Version, reload = await ReloadAsync() };
            }),
        new("add_service_instance", Manage, "Adds another instance of an installed server, with its own port and data.",
            [new("component", "For example redis or mariadb"), new("name", "Name of the instance", false), new("version", "Installed line or version", false), new("port", "Port", false, "integer")],
            async a =>
            {
                var service = _operations.AddService(Recipe(a), Text(a, "name"), Text(a, "version"), Number(a, "port", 0));
                return new { service.Name, service.Port, reload = await ReloadAsync() };
            }),
        new("set_service_autostart", Manage, "Turns autostart of a service on or off. A service assigned to sites also needs at least one enabled site with autostart.", [Service, new("enabled", "true or false", true, "boolean")], a =>
        {
            _operations.SetServiceAutostart(Text(a, "service"), bool.Parse(Text(a, "enabled")));
            return Value(null);
        }),
        new("create_database", Manage, "Creates a database and optionally assigns it to a site.",
            [Service, new("name", "Name of the database"), new("domain", "Site that will use the database", false)], async a =>
            {
                await Databases.CreateAsync(home, Server(a), Text(a, "name"));
                if (Has(a, "domain"))
                {
                    _operations.LinkDatabase(Text(a, "domain"), Text(a, "service"), Text(a, "name"));
                }

                return null;
            }),
        new("backup_database", Manage, "Stores a compressed copy of a database.", [Service, Name], async a => await Backups.CreateAsync(home, Server(a), Text(a, "name"))),
        new("export_database", Manage, "Writes a database to an SQL file; a name ending with .gz is compressed.", [Service, Name, new("file", "Absolute path of the new file")], async a =>
        {
            var file = Text(a, "file");
            if (File.Exists(file) || !Path.IsPathFullyQualified(file) || !(file.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".sql.gz", StringComparison.OrdinalIgnoreCase)))
            {
                throw new VhostelException("Podaj pełną ścieżkę nowego pliku .sql albo .sql.gz.");
            }

            await Backups.ExportAsync(home, Server(a), Text(a, "name"), file);
            return null;
        }),
        new("install_app", Manage, "Downloads an application or creates a project from a Composer package, with its site and database. Takes several minutes. The directory must be new or empty.",
            [
                new("app", "Identifier from list_apps, or a Composer package such as vendor/name"), new("domain", "Domain of the new site, for example shop.test"),
                new("path", "Absolute path; by default a directory of the program", false), new("php", "PHP line; chosen automatically by default", false), new("service", "Database service; chosen automatically by default, - for none", false),
            ],
            async a =>
            {
                var domain = Validation.Domain(Text(a, "domain"));
                var isPackage = Text(a, "app").Contains('/');
                var result = await new AppCatalog(home, commandLineTool, _ => { }).InstallAsync(new AppRequest(isPackage ? "" : Text(a, "app"), Nullable(a, "path") ?? AppCatalog.SuggestPath(home, domain), domain)
                {
                    Package = isPackage ? Text(a, "app") : "", Php = Text(a, "php"), DatabaseServer = Text(a, "service"),
                });
                return new { result.Domain, result.Path, result.Php, result.DatabaseName, databaseConfigured = result.Configured, result.Warnings, reload = await ReloadAsync() };
            }),
        new("set_xdebug", Manage, "Turns the PHP debugger of a site on or off and downloads it when needed.", [Domain, new("enabled", "true or false", true, "boolean")], async a =>
        {
            await _operations.SetXdebugAsync(Text(a, "domain"), bool.Parse(Text(a, "enabled")), _ => { });
            return await ReloadAsync();
        }),
        new("set_node", Manage, "Selects an installed Node.js version for the terminal and the background processes of a site.", [Domain, new("version", "Line such as 24, an exact version, auto for .nvmrc or the default version, or system for the one from Windows")], async a =>
        {
            _operations.SetTool(Text(a, "domain"), NodeVersions.Id, Text(a, "version") is "auto" ? "" : Text(a, "version"));
            return await ReloadAsync();
        }),
        new("set_python", Manage, "Selects an installed Python version for the terminal and the background processes of a site.", [Domain, new("version", "Line such as 3.14, an exact version, auto for .python-version or the default version, or system for the one from Windows")], async a =>
        {
            _operations.SetTool(Text(a, "domain"), PythonVersions.Id, Text(a, "version") is "auto" ? "" : Text(a, "version"));
            return await ReloadAsync();
        }),
        new("set_php_ini", Manage, "Replaces the own php.ini of a site, which overrides global settings. An empty text removes it.", [Domain, new("text", "php.ini directives, one per line", false)], async a =>
        {
            _operations.SaveSiteIni(Text(a, "domain"), Text(a, "text"));
            return await ReloadAsync();
        }),
        new("composer", Manage, "Runs Composer in the project of a site, with the PHP version of that site.", [Domain, new("command", "install, update, require or remove"), new("package", "Package for require and remove, for example monolog/monolog or monolog/monolog:^3", false)], async a =>
        {
            var output = new List<string>();
            var site = home.LoadSites().Find(item => item.Domain == Text(a, "domain")) ?? throw new VhostelException($"Nie ma strony {Text(a, "domain")}.");
            await Composer.RunForSiteAsync(home, site, Text(a, "command"), Text(a, "package"), output.Add);
            return new { output = string.Join('\n', output.TakeLast(60)) };
        }),
        new("apply_update", Manage, "Installs a newer version reported by check_updates within the same release line.", [new("component", "Component from check_updates"), new("installed", "Installed version from check_updates")], async a =>
        {
            var updates = new Updates(home, commandLineTool);
            var update = (await updates.CheckAsync(false)).Components.Find(item => item.Component == Text(a, "component") && item.Installed == Text(a, "installed"))
                ?? throw new VhostelException("Ta wersja jest już aktualna.");
            return new { warnings = await updates.ApplyAsync(update, _ => { }) };
        }),
        new("update_hosts", Manage, "Writes the domains of all sites to the Windows hosts file. Windows asks the user for permission.", [], _ =>
        {
            _operations.UpdateHosts(commandLineTool);
            return Value(null);
        }),
        new("stop_sharing", Manage, "Closes the public tunnel.", [], async _ => await ControlPipe.RequestAsync(home, "unshare")),

        new("save_settings", Full, "Replaces the global settings file vhostel.yml after validation. The access level of AI agents cannot be changed this way.", [new("yaml", "Complete new content")], async a =>
        {
            SaveSettings(Text(a, "yaml"));
            return await ReloadAsync();
        }),
        new("share_site", Full, "Makes a site reachable from the internet through ngrok and returns its public address. Confirm with the user first.", [Domain],
            async a => await ControlPipe.RequestAsync(home, "share " + Validation.Domain(Text(a, "domain"))) ?? throw new VhostelException("Vhostel nie działa.")),
        new("remove_site", Full, "Removes a site from the program. Project files stay on disk.", [Domain], async a =>
        {
            _operations.RemoveSite(Text(a, "domain"));
            return await ReloadAsync();
        }),
        new("remove_service", Full, "Removes a service definition. Its data stays on disk.", [Service], async a =>
        {
            _operations.RemoveService(Text(a, "service"));
            return await ReloadAsync();
        }),
        new("import_database", Full, "Runs an SQL file (.sql, .gz or .zip) in a database. The previous content is copied first.", [Service, Name, new("file", "Absolute path of the file")],
            async a => new { previousContent = (await Backups.ImportAsync(home, Server(a), Text(a, "name"), Text(a, "file")))?.File }),
        new("restore_database", Full, "Replaces a database by a copy from list_backups. The previous content is copied first.", [Service, Name, new("file", "File name from list_backups")],
            async a => new { previousContent = (await Backups.RestoreAsync(home, Server(a), Text(a, "name"), Text(a, "file")))?.File }),
        new("upgrade", Full, "Moves a site (PHP) or a database service to a newer release line in verified steps; a failed step is undone. Confirm with the user first.", [Kind, Target, new("line", "Line from upgrade_paths")], async a =>
            Text(a, "kind") == "site" ? await Upgrade().UpgradeSiteAsync(Text(a, "name"), Text(a, "line")) : await Upgrade().UpgradeServiceAsync(Text(a, "name"), Text(a, "line"))),
        new("drop_database", Full, "Deletes a database; a copy of its content stays in list_backups. In Redis empties the numbered database without a copy.", [Service, new("name", "Name of the database, or its number in Redis")], async a =>
        {
            return new { previousContent = (await Backups.DropAsync(home, Server(a), Text(a, "name")))?.File };
        }),
        new("uninstall_version", Full, "Removes an installed version that nothing uses.", [new("component", "For example php"), new("version", "Exact version")], a =>
        {
            _operations.Uninstall(new RuntimeStore(home).List(Text(a, "component")).FirstOrDefault(item => item.Version == Text(a, "version"))
                ?? throw new VhostelException("Ta wersja nie jest już zainstalowana."));
            return Value(null);
        }),
    ];

    private Upgrades Upgrade() => new(home, commandLineTool, _ => { });

    private Endpoint Server(JsonElement arguments) => Databases.Running(home, Text(arguments, "service"));

    private Recipe Recipe(JsonElement arguments)
    {
        var id = Text(arguments, "component");
        return home.LoadRecipes().GetValueOrDefault(id) is { BuiltIn: true } recipe ? recipe : throw new VhostelException($"Nieznany składnik {id}.");
    }

    /** <summary>An agent must not raise its own permissions.</summary> */
    private void SaveSettings(string yaml)
    {
        if (Home.Parse<Settings>(yaml, home.SettingsFile).Mcp != Level())
        {
            throw new VhostelException("Poziom dostępu agenta może zmienić tylko użytkownik w zakładce Agent AI.");
        }

        _operations.SaveSettings(yaml);
    }

    private async Task<object> StatusAsync()
    {
        var response = await ControlPipe.SendAsync(home, "snapshot");
        var snapshot = response is null ? null : JsonSerializer.Deserialize<Snapshot>(response);
        var sites = home.LoadSites();
        return new
        {
            running = snapshot is not null,
            sites = sites.Select(site => new
            {
                site.Domain, site.Path, site.Proxy, site.Docroot, site.Profile, site.Server, site.Php, site.Enabled, site.Isolate, site.DatabaseServer, site.Database,
                url = snapshot?.Sites.FirstOrDefault(item => item.Domain == site.Domain)?.Url,
                directUrl = snapshot?.Sites.FirstOrDefault(item => item.Domain == site.Domain)?.DirectUrl,
            }),
            processes = snapshot?.Processes.Select(WithoutPassword) ?? [],
            shared = snapshot?.Share,
            services = home.LoadServices().Select(service => new { service.Name, service.Component, service.Version, autostart = Services.StartsAutomatically(service, sites) }),
            installed = new RuntimeStore(home).List().Select(runtime => new { component = runtime.Id, runtime.Version }),
            problems = snapshot?.Problems ?? [],
            missingHosts = _operations.MissingHosts(),
        };
    }

    /** <summary>Reading access must not be enough to sign in to a database.</summary> */
    private bool HidesPasswords => Level() == ReadOnly;

    private string ServiceText(string name)
    {
        var text = File.ReadAllText(_operations.ExistingService(name));
        if (!HidesPasswords)
        {
            return text;
        }

        var service = home.ParseService(text, name);
        service.Password = service.Password == "" ? "" : "***";
        service.Config = WithoutSecrets(service.Config);
        service.Args = WithoutSecrets(service.Args);
        return Home.Serialize(service);
    }

    private string SiteText(string domain)
    {
        var file = _operations.ExistingSite(domain);
        var text = File.ReadAllText(file);
        if (!HidesPasswords)
        {
            return text;
        }

        var site = Home.Parse<SiteConfig>(text, file);
        site.Env = site.Env.ToDictionary(item => item.Key, _ => "***");
        foreach (var process in site.Processes.Values)
        {
            process.Env = process.Env.ToDictionary(item => item.Key, _ => "***");
        }

        return Home.Serialize(site);
    }

    /** <summary>Masks values of options whose names suggest a secret.</summary> */
    private static string WithoutSecrets(string text) =>
        Regex.Replace(text, @"([\w.-]*(?:pass|secret|token|key)[\w.-]*[ \t]*[=: \t][ \t]*)[^\r\n]+", "$1***", RegexOptions.IgnoreCase);

    private ProcessSnapshot WithoutPassword(ProcessSnapshot process) =>
        HidesPasswords && process.Endpoint is { Password.Length: > 0 } endpoint ? process with { Endpoint = endpoint with { Password = "***" } } : process;

    private async Task<string> ReloadAsync() =>
        await ControlPipe.RequestAsync(home, "reload") ?? "Saved. The supervisor is not running, so the change takes effect after start_environment.";

    private FileInfo[] Logs() => new DirectoryInfo(home.Logs).GetFiles("*.log");

    private string ReadLog(JsonElement arguments)
    {
        var file = Logs().FirstOrDefault(item => item.Name == Text(arguments, "name")) ?? throw new VhostelException("Nie ma takiego dziennika.");
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var lines = new Queue<string>();
        var limit = Math.Clamp(Number(arguments, "lines", 100), 1, MaxLogLines);
        while (reader.ReadLine() is { } line)
        {
            lines.Enqueue(line);
            if (lines.Count > limit)
            {
                lines.Dequeue();
            }
        }

        return string.Join('\n', lines);
    }
}
