using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vhostel.Core;

/** <summary>Address under which a running service accepts connections.</summary> */
public sealed record Endpoint(string Name, string Component, string Version, string Scheme, string Address, int Port, int WebPort, string Password);

/** <summary>Turns service definitions into supervised processes and publishes their addresses.</summary> */
public static class Services
{
    private const int InitTimeoutSeconds = 300;

    private static string EndpointsFile(Home home) => Path.Combine(home.Generated, "endpoints.json");

    public static RecipeService Definition(Home home, ServiceConfig service) => Definition(home.LoadRecipes(), service);

    public static RecipeService Definition(Dictionary<string, Recipe> recipes, ServiceConfig service) =>
        recipes.GetValueOrDefault(service.Component)?.Service
        ?? throw new VhostelException($"Usługa {service.Name}: składnik {service.Component} nie jest serwerem.");

    /** <summary>Sites that a service is assigned to.</summary> */
    public static List<SiteConfig> Users(string service, IEnumerable<SiteConfig> sites) =>
        sites.Where(site => site.DatabaseServer == service || site.RedisServer == service).ToList();

    /**
     * <summary>
     * A service assigned to sites starts with Vhostel only when at least one of them needs it;
     * a service without sites follows its own setting.
     * </summary>
     */
    public static bool StartsAutomatically(ServiceConfig service, IEnumerable<SiteConfig> sites) =>
        service.Autostart && Users(service.Name, sites) is var users && (users.Count == 0 || users.Any(site => site is { Enabled: true, Autostart: true }));

    /** <summary>Creates a definition for a freshly installed server unless one already covers it.</summary> */
    public static ServiceConfig? Ensure(Home home, Recipe recipe, Runtime runtime)
    {
        if (recipe.Service is not { } definition)
        {
            return null;
        }

        var line = recipe.Line(runtime.Version);
        var existing = home.LoadServices().Where(service => service.Component == recipe.Id).ToList();
        if (existing.Any(service => !definition.PerLine || service.Version == "" || RuntimeStore.Matches(runtime.Version, service.Version)))
        {
            return null;
        }

        var name = File.Exists(home.ServiceFile(recipe.Id)) ? $"{recipe.Id}-{line.Replace('.', '-')}" : recipe.Id;
        var created = new ServiceConfig { Name = name, Component = recipe.Id, Version = definition.PerLine ? line : "" };
        Save(home, created);
        return created;
    }

    /** <summary>Values proposed for another instance: a free name and a port that no other service uses.</summary> */
    public static ServiceConfig Suggest(Home home, Recipe recipe)
    {
        var definition = Definition(home.LoadRecipes(), new ServiceConfig { Name = recipe.Id, Component = recipe.Id });
        var services = home.LoadServices();
        var recipes = home.LoadRecipes();
        var taken = services.SelectMany(service => recipes.GetValueOrDefault(service.Component)?.Service is { } other
            ? new[] { service.Port == 0 ? other.Port : service.Port, service.WebPort == 0 ? other.WebPort : service.WebPort }
            : []).ToHashSet();
        var address = home.LoadSettings().Address;
        var number = 1;
        while (File.Exists(home.ServiceFile(InstanceName(recipe, number))))
        {
            number++;
        }

        return new ServiceConfig
        {
            Name = InstanceName(recipe, number),
            Component = recipe.Id,
            Port = Ports.Allocate(address, definition.Port, taken),
            WebPort = definition.WebPort == 0 ? 0 : Ports.Allocate(address, definition.WebPort, taken),
        };
    }

    private static string InstanceName(Recipe recipe, int number) => number == 1 ? recipe.Id : $"{recipe.Id}-{number}";

    public static void Save(Home home, ServiceConfig service) =>
        File.WriteAllText(home.ServiceFile(service.Name), Home.Serialize(service) + TranslateComments(Home.ReadDefault("service-help.txt")));

    /** <summary>Writes the native configuration and describes the process that uses it.</summary> */
    public static ProcessSpec Prepare(Home home, RecipeService definition, ServiceConfig service, Runtime runtime, Endpoint endpoint)
    {
        var data = Directory.CreateDirectory(Path.Combine(home.Data, service.Name)).FullName;
        var generated = Directory.CreateDirectory(Path.Combine(home.Generated, "services", service.Name)).FullName;
        var config = Path.Combine(generated, definition.ConfigFile == "" ? "unused" : definition.ConfigFile);
        var values = new Dictionary<string, string>
        {
            ["dir"] = Validation.ConfigPath(runtime.Directory),
            ["data"] = Validation.ConfigPath(data),
            ["config"] = Validation.ConfigPath(config),
            ["address"] = endpoint.Address,
            ["port"] = endpoint.Port.ToString(),
            ["web_port"] = endpoint.WebPort.ToString(),
            ["user"] = service.Config,
        };
        if (definition.ConfigFile != "")
        {
            File.WriteAllText(config, NginxConfig.Render(definition.Config, values));
        }

        return new ProcessSpec(
            service.Name,
            Path.Combine(runtime.Directory, definition.Run.File),
            $"{NginxConfig.Render(definition.Run.Args, values)} {service.Args}".Trim(),
            data,
            new Dictionary<string, string>(),
            RestartPolicy.Always)
        {
            Graceful = true,
            Ready = (endpoint.Address, endpoint.Port),
            Prepare = () =>
            {
                var problem = definition.Init is { } init ? Initialise(runtime, init, data, values) : null;
                if (problem is null && definition.PerLine)
                {
                    DataFiles.Record(home, service.Name, runtime.Version);
                }

                return problem;
            },
        };
    }

    public static void Publish(Home home, IReadOnlyCollection<Endpoint> endpoints)
    {
        var text = JsonSerializer.Serialize(endpoints);
        if (!File.Exists(EndpointsFile(home)) || File.ReadAllText(EndpointsFile(home)) != text)
        {
            File.WriteAllText(EndpointsFile(home), text);
        }

        WritePhpMyAdminConfig(home, endpoints);
        WriteAdminerEntry(home);
    }

    public static List<Endpoint> Endpoints(Home home) =>
        File.Exists(EndpointsFile(home)) ? JsonSerializer.Deserialize<List<Endpoint>>(File.ReadAllText(EndpointsFile(home))) ?? [] : [];

    /** <summary>Tables behind the extended features of phpMyAdmin.</summary> */
    private static readonly string[] StorageTables =
    [
        "bookmark", "relation", "table_info", "table_coords", "pdf_pages", "column_info", "history", "table_uiprefs", "tracking", "userconfig", "recent",
        "favorite", "users", "usergroups", "navigationhiding", "savedsearches", "central_columns", "designer_settings", "export_templates",
    ];

    /** <summary>Renders phpMyAdmin settings listing every running database.</summary> */
    public static string PhpMyAdminConfig(Home home, IEnumerable<Endpoint> endpoints)
    {
        static string Quote(string text) => "'" + text.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

        var temporary = Directory.CreateDirectory(Path.Combine(home.Run, "phpmyadmin")).FullName;
        var text = new StringBuilder("<?php\n// Generated by Vhostel. Own settings belong in config/phpmyadmin.php.\n");
        text.Append($"$cfg['blowfish_secret'] = hex2bin({Quote(Secret(home))});\n");
        text.Append($"$cfg['TempDir'] = {Quote(temporary)};\n$cfg['CheckConfigurationPermissions'] = false;\n");
        var storage = string.Join(", ", StorageTables.Select(table => $"'{(table == "bookmark" ? "bookmarktable" : table)}' => 'pma__{table}'"));
        var index = 0;
        foreach (var server in endpoints.Where(endpoint => endpoint.Scheme == "mysql"))
        {
            text.Append($"""
                $cfg['Servers'][{++index}] = [
                    'verbose' => {Quote($"{server.Name} {server.Version}")}, 'host' => {Quote(server.Address)}, 'port' => {Quote(server.Port.ToString())},
                    'auth_type' => 'config', 'user' => 'root', 'password' => {Quote(server.Password)}, 'AllowNoPassword' => true,
                    'pmadb' => 'phpmyadmin', {storage}
                ];

                """);
        }

        text.Append(Home.ReadDefault("phpmyadmin-storage.php").ReplaceLineEndings("\n"));
        var custom = Quote(Path.Combine(home.Root, "config", "phpmyadmin.php"));
        text.Append($"if (is_file({custom})) {{\n    include {custom};\n}}\n");

        // Without any server phpMyAdmin would ask for a login and password that cannot exist.
        var message = Tr("Żaden serwer MariaDB ani MySQL nie działa. Uruchom go albo dodaj w Vhostelu, w zakładce Usługi, i odśwież tę stronę.");
        text.Append($"if (empty($cfg['Servers'])) {{\n    header('Content-Type: text/html; charset=utf-8');\n    exit({Quote($"<!doctype html><title>phpMyAdmin</title><p style=\"font:18px system-ui;max-width:36em;margin:15vh auto\">{message}</p>")});\n}}\n");
        return text.ToString().ReplaceLineEndings("\n");
    }

    private static void WritePhpMyAdminConfig(Home home, IReadOnlyCollection<Endpoint> endpoints)
    {
        var target = Path.Combine(home.Generated, "phpmyadmin.php");
        File.WriteAllText(target, PhpMyAdminConfig(home, endpoints));
        foreach (var runtime in new RuntimeStore(home).List("phpmyadmin").Where(item => !item.IsLinked))
        {
            var entry = Path.Combine(runtime.Directory, "config.inc.php");
            if (!File.Exists(entry))
            {
                File.WriteAllText(entry, $"<?php\nrequire '{Validation.ConfigPath(target).Replace("'", "\\'")}';\n");
            }
        }
    }

    /** <summary>Adds an entry page that accepts local accounts without a password.</summary> */
    private static void WriteAdminerEntry(Home home)
    {
        foreach (var runtime in new RuntimeStore(home).List("adminer").Where(item => !item.IsLinked))
        {
            var entry = Path.Combine(runtime.Directory, "index.php");
            if (!File.Exists(entry))
            {
                File.WriteAllText(entry, Home.ReadDefault("adminer-index.php"));
            }
        }
    }

    private static string Secret(Home home)
    {
        var file = Path.Combine(home.Run, "phpmyadmin.secret");
        if (!File.Exists(file))
        {
            File.WriteAllText(file, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)));
        }

        return File.ReadAllText(file);
    }

    private static string? Initialise(Runtime runtime, RecipeCommand init, string data, Dictionary<string, string> values)
    {
        // The marker lies next to the data, because initialisers require an empty directory.
        var marker = data.TrimEnd('\\', '/') + ".incomplete";
        if (File.Exists(marker))
        {
            // It is created for an empty directory only, so nothing but remains of an interrupted attempt is lost.
            Directory.Delete(data, true);
            Directory.CreateDirectory(data);
        }
        else if (Path.Exists(Path.Combine(data, init.Creates)))
        {
            return null;
        }
        else if (!Directory.EnumerateFileSystemEntries(data).Any())
        {
            File.WriteAllText(marker, "");
        }

        var (code, output) = RuntimeStore.Execute(Path.Combine(runtime.Directory, init.File), NginxConfig.Render(init.Args, values), data, InitTimeoutSeconds);
        if (code == 0)
        {
            File.Delete(marker);
        }

        return code == 0 ? null : $"Przygotowanie katalogu danych nie powiodło się (kod {code}): {output}";
    }
}
