using System.ComponentModel;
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
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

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
        return await CompleteAsync(recipe, await store.InstallAsync(recipe, version, log, progress), store);
    }

    public async Task<Runtime> ImportAsync(Recipe recipe, string path)
    {
        var store = new RuntimeStore(home);
        return await CompleteAsync(recipe, store.Import(recipe, path), store);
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
            ? home.LoadSites().FirstOrDefault(site => site.Php != "" && Needs(site.Php))?.Domain
            : runtime.Id == ApacheConfig.Server && others.Count == 0 ? home.LoadSites().FirstOrDefault(site => site.UsesApache)?.Domain
            : home.LoadServices().FirstOrDefault(service => service.Component == runtime.Id && Needs(service.Version))?.Name;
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
    public SitePlan PrepareSite(string path, string? domain = null, string? php = null, string? profile = null, string? docroot = null, string server = "")
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var settings = home.LoadSettings();
        var site = new SiteConfig
        {
            Path = path,
            Domain = string.IsNullOrWhiteSpace(domain) ? SuggestDomain(path, settings.Tld) : domain.Trim().ToLowerInvariant(),
            Php = php ?? "",
            Profile = profile ?? "",
            Docroot = docroot ?? "",
            Server = server,
        };
        var plan = Plan.BuildSite(home, settings, new RuntimeStore(home), home.LoadProfiles(), site);
        if (docroot is null && plan.Profile.Docroot == "" && Plan.PublicDirectories(path) is [not ".", ..] found)
        {
            site.Docroot = found[0];
            plan = Plan.BuildSite(home, settings, new RuntimeStore(home), home.LoadProfiles(), site);
        }

        site.Profile = plan.Profile.Id;
        return plan;
    }

    public SitePlan AddSite(string path, string? domain = null, string? php = null, string? profile = null, string? docroot = null, string server = "")
    {
        var plan = PrepareSite(path, domain, php, profile, docroot, server);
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

    public void RemoveSite(string domain) => File.Delete(ExistingSite(domain));

    public EffectiveConfig EffectiveConfig(string domain)
    {
        ExistingSite(domain);
        var plan = Plan.Build(home);
        var site = plan.Sites.FirstOrDefault(item => item.Site.Domain == domain)
            ?? throw new VhostelException(plan.Problems.FirstOrDefault(p => p.StartsWith(domain + ":", StringComparison.Ordinal)) ?? Tr($"Strona {domain} jest wyłączona."));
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
    public void ClearHosts() => WriteHosts(HostsFile.Render(HostsFile.Read(), home.LoadSettings().Address, []));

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

        try
        {
            using var process = Process.Start(new ProcessStartInfo(commandLineTool, $"--home \"{home.Root}\" hosts --elevated")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            })!;
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new VhostelException("Zapis pliku hosts nie powiódł się. Może go blokować program antywirusowy.");
            }
        }
        catch (Win32Exception exception)
        {
            throw new VhostelException("Nie udzielono zgody administratora, plik hosts pozostał bez zmian.", exception);
        }
    }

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

    private List<string> HostNames(Func<SiteConfig, bool> filter) =>
        [.. home.LoadSites().Where(filter).Concat(Plan.BundledSites(home, home.LoadSettings(), new RuntimeStore(home))).SelectMany(site => site.Names)];

    private static string SuggestDomain(string path, string tld)
    {
        var name = string.Concat(Path.GetFileName(path).ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')).Trim('-');
        return $"{(name == "" ? "strona" : name)}.{tld}";
    }
}
