using System.Diagnostics;
using Microsoft.Win32;

namespace Vhostel.Core;

/** <summary>Final configuration of a site; Apache is empty for sites served by nginx.</summary> */
public sealed record EffectiveConfig(string Ini, string Nginx, string Apache);

/** <summary>Services start the sites and servers; Tray shows the program icon.</summary> */
public sealed record AutostartMode(bool Services, bool Tray);

/** <summary>User-level operations shared by the command line and the desktop application.</summary> */
public sealed class Operations(Home home)
{
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /** <summary>What happens after signing in to Windows.</summary> */
    public static AutostartMode Autostart
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            var command = key?.GetValue("Vhostel") as string ?? "";
            return new AutostartMode(command.Contains(" --services"), command.Contains(" --tray"));
        }
    }

    public void SetAutostart(AutostartMode mode)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (AutostartCommand(mode) is { } command)
        {
            key.SetValue("Vhostel", command);
        }
        else
        {
            key.DeleteValue("Vhostel", false);
        }
    }

    /** <summary>Uses the window program, because a console program would flash a terminal on every sign-in.</summary> */
    public string? AutostartCommand(AutostartMode mode) => mode is { Services: false, Tray: false }
        ? null
        : $"\"{Path.Combine(AppContext.BaseDirectory, "Vhostel.App.exe")}\" --home \"{home.Root}\"" + (mode.Services ? " --services" : "") + (mode.Tray ? " --tray" : "");

    /** <summary>Installs a component together with everything it needs to work.</summary> */
    public async Task<Runtime> InstallAsync(Recipe recipe, string version, Action<string> log, Action<int>? progress = null)
    {
        var store = new RuntimeStore(home);
        await EnsureWebAsync(recipe, store, log, progress);
        KeepDefaultPhp(recipe, store);
        var runtime = await CompleteAsync(recipe, await store.InstallAsync(recipe, version, log, progress), store);
        if (recipe.Id == "php")
        {
            try
            {
                await Composer.EnsureAsync(home, runtime);
            }
            catch (VhostelException exception)
            {
                // PHP works without Composer, which is downloaded again when it is needed.
                log(Tr($"Nie pobrano Composera: {exception.Message}"));
            }
        }

        return runtime;
    }

    public async Task<Runtime> ImportAsync(Recipe recipe, string path)
    {
        var store = new RuntimeStore(home);
        await EnsureWebAsync(recipe, store, _ => { }, null);
        KeepDefaultPhp(recipe, store);
        return await CompleteAsync(recipe, store.Import(recipe, path), store);
    }

    /** <summary>PHP is useless without nginx, and web panels need both, therefore missing parts are downloaded together with them.</summary> */
    private async Task EnsureWebAsync(Recipe recipe, RuntimeStore store, Action<string> log, Action<int>? progress)
    {
        var isPanel = recipe.Id is "phpmyadmin" or "adminer";
        if (recipe.Id != "php" && !isPanel)
        {
            return;
        }

        var recipes = home.LoadRecipes();
        if (store.List("nginx").Count == 0)
        {
            await store.InstallAsync(recipes["nginx"], "", log, progress);
        }

        if (isPanel && !store.List("php").Any(runtime => RuntimeStore.ParseVersion(runtime.Version) >= new Version(7, 4)))
        {
            await InstallAsync(recipes["php"], "8.5", log, progress);
        }
    }

    /** <summary>Sites without their own version would otherwise move to every newer line as soon as it is added for another site.</summary> */
    private void KeepDefaultPhp(Recipe recipe, RuntimeStore store)
    {
        if (recipe.Id == "php" && home.LoadSettings().Php == "" && store.List("php").FirstOrDefault() is { } current)
        {
            SetDefaultPhp(recipe.Line(current.Version));
        }
    }

    /** <summary>Version of all sites that do not choose their own.</summary> */
    public void SetDefaultPhp(string version)
    {
        new RuntimeStore(home).Resolve("php", version);
        SaveSettings(Home.SetScalar(File.ReadAllText(home.SettingsFile), "php", version));
    }

    private async Task<Runtime> CompleteAsync(Recipe recipe, Runtime runtime, RuntimeStore store)
    {
        if (recipe.Id == "php")
        {
            await store.EnsureCertificateBundleAsync();
        }

        Services.Ensure(home, recipe, runtime);
        return runtime;
    }

    /** <summary>Refuses to remove a version that a site or a service depends on.</summary> */
    public void Uninstall(Runtime runtime)
    {
        var others = new RuntimeStore(home).List(runtime.Id).Where(other => other.StoreDirectory != runtime.StoreDirectory).ToList();
        bool Needs(string specification) => RuntimeStore.Matches(runtime.Version, specification) && !others.Any(other => RuntimeStore.Matches(other.Version, specification));

        var user = runtime.Id == "php"
            ? home.LoadSites().FirstOrDefault(site => !site.UsesProxy && (site.Php == "" ? home.LoadSettings().Php : site.Php) is not "" and var wanted && Needs(wanted))?.Domain
            : runtime.Id == ApacheConfig.Server && others.Count == 0 ? home.LoadSites().FirstOrDefault(site => site.UsesApache)?.Domain
            : runtime.Id is NodeVersions.Id or PythonVersions.Id ? ToolUsers(runtime.Id).FirstOrDefault(item => Needs(item.Version)).Name
            : home.LoadServices().FirstOrDefault(service => service.Component == runtime.Id && Needs(DataFiles.Specification(home, home.LoadRecipes()[service.Component], service)))?.Name;
        if (user is not null)
        {
            throw new VhostelException($"{runtime.Id} {runtime.Version} jest używane przez {user}. Najpierw zmień tam wersję albo usuń tę pozycję.");
        }

        RuntimeStore.Remove(runtime);
    }

    public string ExistingService(string name)
    {
        var file = home.ServiceFile(name);
        return File.Exists(file) ? file : throw new VhostelException($"Nie ma usługi {name}.");
    }

    /** <summary>Adds another instance of an installed server, with its own name, port and data.</summary> */
    public ServiceConfig AddService(Recipe recipe, string name = "", string version = "", int port = 0)
    {
        var runtime = new RuntimeStore(home).Resolve(recipe.Id, version);
        var service = Services.Suggest(home, recipe);
        service.Name = name == "" ? service.Name : name;
        service.Version = recipe.Service!.PerLine ? recipe.Line(runtime.Version) : "";
        service.Port = port == 0 ? service.Port : port;
        Validation.Service(service);
        if (File.Exists(home.ServiceFile(service.Name)))
        {
            throw new VhostelException($"Usługa {service.Name} już istnieje.");
        }

        Services.Save(home, service);
        return service;
    }

    public void SetServiceAutostart(string name, bool value)
    {
        var (file, key) = name == Engine.Web ? (home.SettingsFile, "webAutostart") : (ExistingService(name), "autostart");
        File.WriteAllText(file, Home.SetScalar(File.ReadAllText(file), key, value ? "true" : "false"));
    }

    public void SaveService(string name, string yaml)
    {
        var file = ExistingService(name);
        Services.Definition(home, home.ParseService(yaml, name));
        File.WriteAllText(file, yaml);
    }

    /** <summary>Removes the definition; the data directory stays on disk.</summary> */
    public void RemoveService(string name) => File.Delete(ExistingService(name));

    /** <summary>Fills omitted values by inspecting the project directory, without saving anything.</summary> */
    public SitePlan PrepareSite(string path, string? domain = null, string? php = null, string? profile = null, string? docroot = null, string server = "", string command = "")
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var settings = home.LoadSettings();
        if (command == "" && (profile is null ? docroot is null : AppServer.Profiles.Contains(profile)) && Directory.Exists(path) && AppServer.Suggest(path) is { } suggestion)
        {
            (profile, command) = (suggestion.Profile, suggestion.Command);
        }

        var site = new SiteConfig
        {
            Path = path,
            Domain = string.IsNullOrWhiteSpace(domain) ? SuggestDomain(path, settings.Tld) : domain.Trim().ToLowerInvariant(),
            Php = php ?? "",
            Profile = profile ?? "",
            Docroot = docroot ?? (command == "" ? "" : "."),
            Server = server,
            Command = command,
        };
        var plan = Plan.BuildSite(home, settings, new RuntimeStore(home), home.LoadProfiles(), site);
        if (docroot is null && command == "" && plan.Profile.Docroot == "" && Plan.PublicDirectories(path) is [not ".", ..] found)
        {
            site.Docroot = found[0];
            plan = Plan.BuildSite(home, settings, new RuntimeStore(home), home.LoadProfiles(), site);
        }

        site.Profile = plan.Profile.Id;
        return plan;
    }

    public SitePlan AddSite(string path, string? domain = null, string? php = null, string? profile = null, string? docroot = null, string server = "", string command = "")
    {
        var plan = PrepareSite(path, domain, php, profile, docroot, server, command);
        home.CreateSite(plan.Site);
        return plan;
    }

    public string ExistingSite(string domain)
    {
        var file = home.SiteFile(domain);
        return File.Exists(file) ? file : throw new VhostelException($"Nie ma strony {domain}.");
    }

    public void SetPhp(string domain, string version)
    {
        var file = ExistingSite(domain);
        new RuntimeStore(home).Resolve("php", version);
        File.WriteAllText(file, Home.SetScalar(File.ReadAllText(file), "php", version));
    }

    /** <summary>Points a site at another project directory and keeps its root folder when it exists there too.</summary> */
    public void SetPath(string domain, string path)
    {
        var file = ExistingSite(domain);
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var site = home.LoadSites().First(item => item.Domain == domain);
        var yaml = Home.SetScalar(File.ReadAllText(file), "path", path);
        if (site.Docroot is not ("" or ".") && !Directory.Exists(Path.Combine(path, site.Docroot)))
        {
            yaml = Home.SetScalar(yaml, "docroot", Plan.PublicDirectories(path).FirstOrDefault() ?? ".");
        }

        SaveSite(domain, yaml);
    }

    /** <summary>Sets the directory visible in the browser, relative to the project; a dot means the project itself.</summary> */
    public void SetDocroot(string domain, string docroot)
    {
        var file = ExistingSite(domain);
        var path = home.LoadSites().First(site => site.Domain == domain).Path;
        if (!Directory.Exists(Path.Combine(path, docroot)))
        {
            throw new VhostelException($"Katalog nie istnieje: {Path.Combine(path, docroot)}");
        }

        SaveSite(domain, Home.SetScalar(File.ReadAllText(file), "docroot", docroot.Replace('\\', '/')));
    }

    /** <summary>Selects nginx alone or Apache behind nginx.</summary> */
    public void SetServer(string domain, string server)
    {
        var file = ExistingSite(domain);
        if (server is ApacheConfig.Server or ApacheConfig.Hybrid)
        {
            new RuntimeStore(home).Resolve(ApacheConfig.Server, "");
        }

        SaveSite(domain, Home.SetScalar(File.ReadAllText(file), "server", server));
    }

    /** <summary>Changes the command and the port of the server brought by the project; port zero is chosen automatically.</summary> */
    public void SetCommand(string domain, string command, int port)
    {
        var file = ExistingSite(domain);
        SaveSite(domain, Home.SetScalar(Home.SetScalar(File.ReadAllText(file), "port", port.ToString()), "command", command.Trim()));
    }

    /** <summary>Adds a site that forwards traffic to a server that is already running.</summary> */
    public SiteConfig AddProxy(string domain, string address)
    {
        var site = new SiteConfig { Domain = domain.Trim().ToLowerInvariant(), Proxy = ProxyTarget.Parse(address).ToString() };
        Validation.Site(site, "nowa strona");
        ProxyTarget.Parse(address).Verify(home.LoadSettings(), site);
        home.CreateSite(site);
        return site;
    }

    public void SetProxy(string domain, string address)
    {
        var file = ExistingSite(domain);
        var site = home.LoadSites().First(item => item.Domain == domain);
        if (!site.UsesProxy)
        {
            throw new VhostelException($"Strona {domain} ma własny katalog. Dla adresu docelowego dodaj nową stronę.");
        }

        var target = ProxyTarget.Parse(address);
        target.Verify(home.LoadSettings(), site);
        SaveSite(domain, Home.SetScalar(File.ReadAllText(file), "proxy", target.ToString()));
    }

    /** <summary>Remembers which database belongs to a site; the application itself is not changed.</summary> */
    public void LinkDatabase(string domain, string server, string database)
    {
        var file = ExistingSite(domain);
        ExistingService(server);
        SaveSite(domain, Home.SetScalar(Home.SetScalar(File.ReadAllText(file), "database", database), "databaseServer", server));
    }

    public void LinkRedis(string domain, string server, int database)
    {
        var file = ExistingSite(domain);
        ExistingService(server);
        SaveSite(domain, Home.SetScalar(Home.SetScalar(File.ReadAllText(file), "redisDatabase", database.ToString()), "redisServer", server));
    }

    public void SetMcp(string access) => SaveSettings(Home.SetScalar(File.ReadAllText(home.SettingsFile), "mcp", access));

    public void SetFlag(string domain, string key, bool value)
    {
        if (key is not ("https" or "enabled" or "isolate" or "autostart"))
        {
            throw new VhostelException($"Nieznane ustawienie {key}.");
        }

        var file = ExistingSite(domain);
        File.WriteAllText(file, Home.SetScalar(File.ReadAllText(file), key, value ? "true" : "false"));
    }

    /** <summary>Saves text edited by the user only after it parses and passes validation.</summary> */
    public void SaveSite(string domain, string yaml)
    {
        var file = ExistingSite(domain);
        var site = Home.Parse<SiteConfig>(yaml, file);
        Validation.Site(site, file);
        if (site.Domain != domain)
        {
            throw new VhostelException("Domeny nie można zmienić w tym miejscu. Dodaj stronę pod nową nazwą albo użyj pola aliases.");
        }

        File.WriteAllText(file, yaml);
    }

    /** <summary>Sets how long PHP waits without traffic on the sites before it releases memory; 0 keeps it running.</summary> */
    public void SetIdle(int minutes) =>
        SaveSettings(Home.SetScalar(File.ReadAllText(home.SettingsFile), "phpIdleMinutes", minutes.ToString()));

    /** <summary>Changes ports of all sites and the additional ports of web panels, where 0 means none.</summary> */
    public void SetPorts(int http, int https, int phpMyAdmin, int adminer)
    {
        var text = File.ReadAllText(home.SettingsFile);
        foreach (var (key, port) in new[] { ("httpPort", http), ("httpsPort", https), ("phpMyAdminPort", phpMyAdmin), ("adminerPort", adminer) })
        {
            text = Home.SetScalar(text, key, port.ToString());
        }

        SaveSettings(text);
    }

    /** <summary>Changes the ending of suggested domains and of web panels; existing sites keep their addresses.</summary> */
    public void SetTld(string tld, string commandLineTool)
    {
        if (!Validation.LocalTlds.Contains(tld))
        {
            throw new VhostelException($"Nieobsługiwana końcówka domen: {tld}. Dostępne: {string.Join(", ", Validation.LocalTlds)}");
        }

        var old = home.LoadSettings();
        SaveSettings(Home.SetScalar(File.ReadAllText(home.SettingsFile), "tld", tld));
        if (tld != old.Tld && LocalDns.IsRegistered(old.Address, old.Tld))
        {
            Elevation.Run(home, commandLineTool, "dns --elevated on", $"Windows nie przyjął reguły DNS dla domen .{tld}.");
        }
    }

    public void SetUpdateCheck(bool enabled) =>
        SaveSettings(Home.SetScalar(File.ReadAllText(home.SettingsFile), "updateCheck", enabled ? "true" : "false"));

    public void SetLanguage(string code)
    {
        SaveSettings(Home.SetScalar(File.ReadAllText(home.SettingsFile), "language", code));
        Use(code);
    }

    public void SaveSettings(string yaml)
    {
        Validation.Settings(Home.Parse<Settings>(yaml, home.SettingsFile));
        File.WriteAllText(home.SettingsFile, yaml);
    }

    public void RemoveSite(string domain)
    {
        File.Delete(ExistingSite(domain));
        File.Delete(home.SiteIniFile(domain));
    }

    public string SiteIni(string domain)
    {
        ExistingSite(domain);
        return File.Exists(home.SiteIniFile(domain)) ? File.ReadAllText(home.SiteIniFile(domain)) : "";
    }

    /** <summary>Saves the own php.ini of a site after PHP has read it without a syntax error; an empty text removes the file.</summary> */
    public void SaveSiteIni(string domain, string text)
    {
        ExistingSite(domain);
        var site = home.LoadSites().First(item => item.Domain == domain);
        var php = new RuntimeStore(home).Resolve("php", site.Php == "" ? home.LoadSettings().Php : site.Php);
        var target = home.SiteIniFile(domain);
        if (text.Trim() == "")
        {
            File.Delete(target);
            return;
        }

        var draft = target + ".tmp";
        try
        {
            File.WriteAllText(draft, text);
            var (_, output) = RuntimeStore.Execute(Path.Combine(php.Directory, "php.exe"), ["-c", draft, "-d", "display_startup_errors=1", "-r", ""], php.Directory);
            if (output.Split('\n').FirstOrDefault(line => line.Contains("syntax error", StringComparison.OrdinalIgnoreCase)) is { } problem)
            {
                throw new VhostelException($"PHP nie może odczytać tych ustawień: {problem.Replace(draft, "php.ini").Trim()}");
            }

            File.Move(draft, target, true);
        }
        finally
        {
            File.Delete(draft);
        }
    }

    public EffectiveConfig EffectiveConfig(string domain)
    {
        ExistingSite(domain);
        var plan = Plan.Build(home);
        var site = plan.Sites.FirstOrDefault(item => item.Site.Domain == domain)
            ?? throw new VhostelException(plan.Problems.FirstOrDefault(p => p.StartsWith(domain + ":", StringComparison.Ordinal)) ?? Tr($"Strona {domain} jest wyłączona."));
        site = site with { AppPort = site.Site.Port == 0 ? AppServer.FirstPort : site.Site.Port };
        var certificate = site.Site.Https ? new Certificates(home).Ensure([.. site.Site.Names]) : null;
        // Internal ports are the preferred ones; a running environment may have chosen others.
        var front = new FrontPorts(plan.Settings.HttpPort, plan.Settings.HttpsPort) { Apache = (Engine.FirstApachePort, Engine.FirstApachePort + 1) };
        return new EffectiveConfig(
            site.Pool.Ini,
            NginxConfig.Site(home, plan, site, front, certificate),
            site.Site.UsesApache
                ? ApacheConfig.Site(home, plan, site, front, new FrontPorts(front.Apache.Http, front.Apache.Https), [.. Enumerable.Range(plan.Settings.FirstPoolPort, site.Pool.PortCount)], certificate)
                : "");
    }

    public List<string> MissingHosts() =>
        HostsFile.Missing(HostsFile.Read(), home.LoadSettings().Address, HostNames(site => site.Enabled));

    /** <summary>Entries written earlier whose sites no longer exist.</summary> */
    public List<string> StaleHosts() => [.. HostsFile.Managed(HostsFile.Read()).Except(HostNames(_ => true), StringComparer.OrdinalIgnoreCase)];

    /** <summary>Removes all entries written by the program; requires administrator rights.</summary> */
    public void ClearHosts()
    {
        var current = HostsFile.Read();
        if (HostsFile.Render(current, home.LoadSettings().Address, []) is var content && content.ReplaceLineEndings("\n").TrimEnd() != current.ReplaceLineEndings("\n").TrimEnd())
        {
            WriteHosts(content);
        }
    }

    /** <summary>Updates the hosts file, asking Windows for elevation when it is required.</summary> */
    public void UpdateHosts(string commandLineTool)
    {
        if (RenderHosts() is null)
        {
            return;
        }

        if (Environment.IsPrivilegedProcess)
        {
            WriteHosts();
            return;
        }

        Elevation.Run(home, commandLineTool, "hosts --elevated", $"Zapis pliku {HostsFile.SystemPath} nie powiódł się. Może go blokować program antywirusowy.");
    }

    /** <summary>Turns the local name server on or off. Names covered by it leave the hosts file.</summary> */
    public void SetDns(bool enabled, string commandLineTool)
    {
        var settings = home.LoadSettings();
        if (enabled && !LocalDns.IsRegistered(settings.Address, settings.Tld))
        {
            // An occupied port would leave the domains without any answer, so it is checked before Windows is changed.
            new LocalDns(settings.Address, settings.Tld).Dispose();
        }

        Elevation.Run(home, commandLineTool, $"dns --elevated {(enabled ? "on" : "off")}", $"Windows nie przyjął reguły DNS dla domen .{settings.Tld}.");
    }

    /** <summary>Elevated part of <see cref="SetDns"/>.</summary> */
    public void WriteDns(bool enabled)
    {
        var settings = home.LoadSettings();
        if (enabled)
        {
            LocalDns.Register(settings.Address, settings.Tld);
        }
        else
        {
            LocalDns.Unregister();
        }

        WriteHosts();
    }

    public void SetDefender(bool excluded, string commandLineTool) =>
        Elevation.Run(home, commandLineTool, excluded ? $"defender --elevated on {Defender.Fingerprint(Defender.Proposed(home))}" : "defender --elevated off", $"Windows Defender nie przyjął zmiany. Na komputerach firmowych może ją blokować administrator.");

    /** <summary>Turns the debugger of a site on or off and downloads it when it is missing.</summary> */
    public async Task SetXdebugAsync(string domain, bool enabled, Action<string> log)
    {
        var file = ExistingSite(domain);
        if (enabled)
        {
            var site = home.LoadSites().First(item => item.Domain == domain);
            await Xdebug.EnsureAsync(home, new RuntimeStore(home).Resolve("php", site.Php == "" ? home.LoadSettings().Php : site.Php), log);
        }

        SaveSite(domain, Home.SetScalar(File.ReadAllText(file), "xdebug", enabled ? "true" : "false"));
    }

    /** <summary>Everything that follows a downloaded version of Node.js or Python, including the default one.</summary> */
    public List<(string Name, string Version)> ToolUsers(string id)
    {
        var settings = home.LoadSettings();
        var store = new RuntimeStore(home);
        var isPython = id == PythonVersions.Id;
        var users = new List<(string Name, string Version)>();
        foreach (var site in home.LoadSites().Where(site => !site.UsesProxy))
        {
            var own = isPython ? site.Python : site.Node;
            users.Add((site.Domain, own is not "" and not NodeVersions.System ? own : (isPython ? PythonVersions.Choose(settings, store, site) : NodeVersions.Choose(settings, store, site)).Specification));
            if (isPython && PythonVersions.EnvironmentVersion(site.Path) is { Length: > 0 } version)
            {
                // A virtual environment stops working together with the line it was created with.
                users.Add((site.Domain, RuntimeStore.Line(version)));
            }
        }

        users.Add((Tr("ustawienia domyślne"), isPython ? settings.Python : settings.Node));
        return [.. users.Where(item => item.Version != "").Distinct()];
    }

    /** <summary>Version for sites without their own choice; an empty one means the tool from Windows.</summary> */
    public void SetDefaultTool(string id, string version)
    {
        if (version != "")
        {
            new RuntimeStore(home).Resolve(ToolId(id), version);
        }

        SaveSettings(Home.SetScalar(File.ReadAllText(home.SettingsFile), ToolId(id), version));
    }

    /** <summary>An empty version follows the files of the project and the default version.</summary> */
    public void SetTool(string domain, string id, string version)
    {
        var file = ExistingSite(domain);
        if (version is not "" and not NodeVersions.System)
        {
            new RuntimeStore(home).Resolve(ToolId(id), version);
        }

        SaveSite(domain, Home.SetScalar(File.ReadAllText(file), ToolId(id), version));
    }

    private static string ToolId(string id) => id is NodeVersions.Id or PythonVersions.Id ? id : throw new VhostelException($"Nieznany składnik {id}.");

    public void WriteHosts()
    {
        if (RenderHosts() is { } content)
        {
            WriteHosts(content);
        }
    }

    private void WriteHosts(string content)
    {
        try
        {
            HostsFile.Write(content, Path.Combine(home.Root, "hosts.backup"));
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            throw new VhostelException($"Nie można zapisać pliku hosts: {exception.Message}", exception);
        }
    }

    /** <summary>Returns the new content of the hosts file, or null when it is already up to date.</summary> */
    private string? RenderHosts()
    {
        var current = HostsFile.Read();
        var updated = HostsFile.Render(current, home.LoadSettings().Address, HostNames(_ => true));
        return current.ReplaceLineEndings("\n").TrimEnd() == updated.ReplaceLineEndings("\n").TrimEnd() ? null : updated;
    }

    /** <summary>Names that need an entry in the hosts file; the local name server covers a whole domain.</summary> */
    private List<string> HostNames(Func<SiteConfig, bool> filter)
    {
        var settings = home.LoadSettings();
        var covered = LocalDns.IsRegistered(settings.Address, settings.Tld) ? "." + settings.Tld : null;
        return [.. home.LoadSites().Where(filter).Concat(Plan.BundledSites(home, settings, new RuntimeStore(home))).SelectMany(site => site.Names)
            .Where(name => covered is null || !name.EndsWith(covered, StringComparison.Ordinal))];
    }

    private static string SuggestDomain(string path, string tld)
    {
        var name = string.Concat(Path.GetFileName(path).ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')).Trim('-');
        return $"{(name == "" ? "strona" : name)}.{tld}";
    }
}
