using System.Diagnostics;
using System.Text;

namespace Vhostel.Core;

public sealed record SiteSnapshot(string Domain, string Url, string DirectUrl, string Php, string Profile);

/** <summary>State of one process; Kind is web, worker, service or tunnel.</summary> */
public sealed record ProcessSnapshot(string Name, string Kind, string State, int ProcessId, int Restarts, string Error, Endpoint? Endpoint);

public sealed record Snapshot(bool Web, List<SiteSnapshot> Sites, List<ProcessSnapshot> Processes, List<string> Problems, ShareSnapshot? Share = null);

/**
 * <summary>
 * Brings running processes in line with the configuration. New configuration is validated and its
 * PHP pools are started before nginx switches over, so a mistake leaves the previous state intact.
 * </summary>
 * <param name="home">Data directory.</param>
 * <param name="log">Receives messages for the supervisor log.</param>
 * <param name="only">When set, only this service starts initially, regardless of autostart settings.</param>
 */
public sealed class Engine(Home home, Action<string> log, string? only = null) : IAsyncDisposable
{
    /** <summary>Name under which nginx and all PHP pools are controlled together.</summary> */
    public const string Web = "web";

    private const string TunnelKind = "tunnel";

    private const int FirstSharePort = 8090;
    private const string ApacheProblem = "Apache: ";
    public const int FirstApachePort = 8060;

    private static readonly TimeSpan RetirementTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(15);

    private sealed record RunningPool(int[] Ports, ManagedProcess[] Processes, int IdleMinutes);

    private sealed record RunningApache(ManagedProcess Process, string Configuration, (int Http, int Https) Ports);

    private sealed record Running(string Key, ManagedProcess Process, Endpoint? Endpoint = null);

    /** <summary>Everything needed for reporting, replaced as a whole so that readers need no lock.</summary> */
    private sealed record State(Plan? Plan, FrontPorts? Front, List<(string Kind, ManagedProcess Process, Endpoint? Endpoint)> Active, List<ProcessSnapshot> Idle, List<string> Problems, ShareSnapshot? Share = null);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, RunningPool> _pools = [];
    private readonly Dictionary<string, Running> _workers = [];
    private readonly Dictionary<string, int> _appPorts = [];
    private readonly Dictionary<string, Running> _services = [];
    private readonly Dictionary<string, (bool Run, bool Explicit, bool Autostart)> _wanted = [];
    private readonly List<ProcessSnapshot> _idle = [];
    private readonly Certificates _certificates = new(home);
    private volatile State _state = new(null, null, [], [], []);
    private List<string> _problems = [];
    private ManagedProcess? _nginx;
    private string _nginxDirectory = "";
    private RunningApache? _apache;
    private readonly List<Task> _retiring = [];
    private CancellationTokenSource _hurry = new();
    private FrontPorts? _front;
    private Plan? _plan;
    private ManagedProcess? _tunnel;
    private ShareSnapshot? _share;
    private int _sharePort;
    private LocalDns? _dns;
    private static readonly HttpClient GenerationClient = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(2) };

    private string CurrentConfig => Path.Combine(home.Generated, "nginx");

    public bool HasServices => _services.Count > 0;

    /** <summary>Applies the configuration and returns problems of items that had to be skipped.</summary> */
    public async Task<List<string>> ApplyAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await ApplyLockedAsync();
            return _problems;
        }
        finally
        {
            _gate.Release();
        }
    }

    /** <summary>Starts, stops or restarts a service, a background process or the web server.</summary> */
    public async Task<string> ControlAsync(string action, string name)
    {
        if (action is not ("start" or "stop" or "restart"))
        {
            throw new VhostelException($"Nieznana operacja {action}. Dostępne: start, stop, restart.");
        }

        await _gate.WaitAsync();
        try
        {
            if (name == Web)
            {
                if (action != "start")
                {
                    await StopWebAsync();
                }
            }
            else if (_nginx?.Name == name && action == "restart")
            {
                await _nginx.DisposeAsync();
                _nginx = null;
                name = Web;
            }
            else if (_apache?.Process.Name == name && action == "restart")
            {
                await StopApacheAsync();
                name = Web;
            }
            else if (_pools.FirstOrDefault(pool => pool.Value.Processes.Any(process => process.Name == name)) is { Value: { } pool } found && action == "restart")
            {
                await StopPoolsAsync([pool]);
                _pools.Remove(found.Key);
                name = Web;
            }
            else if (_wanted.ContainsKey(name) || File.Exists(Path.Combine(home.Services, name + ".yml")))
            {
                var processes = _services.ContainsKey(name) ? _services : _workers;
                if (processes.GetValueOrDefault(name) is { } running && (action != "start" || !running.Process.IsAlive))
                {
                    await running.Process.DisposeAsync();
                    processes.Remove(name);
                }
            }
            else
            {
                throw new VhostelException($"Nie ma usługi {name}. Listę pokaże: vhostel status");
            }

            _wanted[name] = (action != "stop", true, _wanted.GetValueOrDefault(name).Autostart);
            VhostelException? failure = null;
            try
            {
                await ApplyLockedAsync();
            }
            catch (VhostelException exception) when (name != Web)
            {
                // A faulty site is reported on its own and must not disguise the result for another service.
                log(Tr($"Błąd: {exception.Message}"));
                failure = exception;
            }

            if (action != "stop" && _problems.Find(problem => problem.StartsWith(name == Web ? ApacheProblem : name + ":", StringComparison.Ordinal)) is { } problem)
            {
                throw new VhostelException(problem);
            }

            if (action != "stop" && name != Web && !_services.ContainsKey(name) && !_workers.ContainsKey(name))
            {
                throw failure ?? new VhostelException($"Nie ma usługi {name}. Listę pokaże: vhostel status");
            }

            return action switch { "start" => Tr($"Uruchomiono: {name}."), "stop" => Tr($"Zatrzymano: {name}."), _ => Tr($"Uruchomiono ponownie: {name}.") };
        }
        finally
        {
            _gate.Release();
        }
    }

    /** <summary>Starts everything marked for autostart in addition to what already runs.</summary> */
    public async Task<string> StartAllAsync()
    {
        await _gate.WaitAsync();
        try
        {
            only = null;
            foreach (var name in _wanted.Where(item => !item.Value.Run).Select(item => item.Key).ToArray())
            {
                _wanted.Remove(name);
            }

            await ApplyLockedAsync();
            return Tr("Uruchomiono wszystkie usługi z autostartem.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /** <summary>Makes one site reachable from the internet, replacing a previously shared one.</summary> */
    public async Task<string> ShareAsync(string domain)
    {
        await _gate.WaitAsync();
        try
        {
            // Only sites added by the user qualify; bundled database panels work without a password.
            if (_front is null || home.LoadSites().All(site => site.Domain != domain))
            {
                throw new VhostelException($"Strona {domain} nie działa, więc nie można jej udostępnić.");
            }

            var agent = new RuntimeStore(home).Resolve(Tunnel.Component, "");
            _ = Tunnel.Token(home);
            await StopTunnelAsync();
            var settings = home.LoadSettings();
            _share = new ShareSnapshot(domain, "");
            _sharePort = Ports.Allocate(settings.Address, FirstSharePort, new HashSet<int>());
            try
            {
                await ApplyLockedAsync();
                if (_share is null)
                {
                    throw new VhostelException($"Strona {domain} nie działa, więc nie można jej udostępnić.");
                }

                if (_plan!.ApacheSites.Any(site => site.Site.Domain == domain) && _apache is not { Process.IsAlive: true })
                {
                    throw new VhostelException($"Strona {domain} nie działa, więc nie można jej udostępnić.");
                }

                (_tunnel, var url) = await Tunnel.OpenAsync(home, agent, settings.Address, _sharePort);
                _share = new ShareSnapshot(domain, url);
                PublishState();
                _ = CleanUpAfterAsync(_tunnel);
                return Tr($"Strona {domain} jest dostępna pod adresem {url}");
            }
            catch
            {
                await StopTunnelAsync();
                await ApplyLockedAsync();
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> StopSharingAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await StopTunnelAsync();
            await ApplyLockedAsync();
            return Tr("Zakończono udostępnianie.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /** <summary>Withdraws the public entry point when the tunnel ends on its own.</summary> */
    private async Task CleanUpAfterAsync(ManagedProcess tunnel)
    {
        await tunnel.Finished;
        try
        {
            await _gate.WaitAsync();
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            if (_tunnel == tunnel)
            {
                await StopTunnelAsync();
                await ApplyLockedAsync();
            }
        }
        catch (VhostelException)
        {
            // The problem has been logged and stays visible in the state.
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task StopTunnelAsync()
    {
        _share = null;
        if (_tunnel is not null)
        {
            await _tunnel.DisposeAsync();
            _tunnel = null;
        }
    }

    public string Status()
    {
        var snapshot = Snapshot();
        var text = new StringBuilder();
        foreach (var site in snapshot.Sites)
        {
            text.AppendLine($"{site.Url,-40} {site.DirectUrl,-24} {(site.Php == "" ? "" : "PHP " + site.Php),-12} {site.Profile}");
        }

        text.AppendLine();
        foreach (var process in snapshot.Processes)
        {
            var endpoint = process.Endpoint is { } e ? $"{e.Address}:{e.Port}" : "";
            text.AppendLine($"{process.Name,-40} {Describe(process.State),-12} PID {process.ProcessId,-7} {Tr("wznowienia")}: {process.Restarts,-3} {endpoint} {process.Error}".TrimEnd());
        }

        if (snapshot.Share is { } share)
        {
            text.AppendLine(Tr($"Strona {share.Domain} jest dostępna pod adresem {share.Url}"));
        }

        foreach (var problem in snapshot.Problems)
        {
            text.AppendLine(Tr($"Problem: {problem}"));
        }

        return text.ToString();
    }

    /** <summary>Returns the current state in a form suitable for other programs.</summary> */
    public Snapshot Snapshot()
    {
        var state = _state;
        var sites = state is { Plan: { } plan, Front: { } front }
            ? plan.Sites.Select(site => new SiteSnapshot(site.Site.Domain, Url(site.Site, front), DirectUrl(site, front, plan.Settings.Address), site.Site.UsesCommand ? "" : site.Pool.Php.Version, site.Profile.Id)).ToList()
            : [];
        var processes = state.Active.Select(item => new ProcessSnapshot(
            item.Process.Name, item.Kind, item.Process.State.ToString().ToLowerInvariant(), item.Process.ProcessId, item.Process.Restarts, item.Process.Error, item.Endpoint));
        return new Snapshot(state.Front is not null, sites, [.. processes, .. state.Idle], state.Problems,
            state.Active.Any(item => item is { Kind: TunnelKind, Process.IsAlive: true }) ? state.Share : null);
    }

    /** <summary>Address that needs neither the hosts file nor a certificate.</summary> */
    private static string DirectUrl(SitePlan site, FrontPorts ports, string address) =>
        ports.Panels.TryGetValue(site.Site.Domain, out var own) ? $"http://{address}:{own}"
        : $"http://{site.DirectAddress}" + (ports.Http == 80 ? "" : $":{ports.Http}");

    public static string Url(SiteConfig site, FrontPorts ports)
    {
        var (scheme, port, standard) = site.Https ? ("https", ports.Https, 443) : ("http", ports.Http, 80);
        return $"{scheme}://{site.Domain}{(port == standard ? "" : $":{port}")}";
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        _dns?.Dispose();
        await _hurry.CancelAsync();
        await Task.WhenAll(Active().Select(item => item.Process.DisposeAsync().AsTask()).Concat(_retiring));
        _gate.Dispose();
    }

    private List<(string Kind, ManagedProcess Process, Endpoint? Endpoint)> Active()
    {
        var web = _pools.Values.SelectMany(pool => pool.Processes);
        return
        [
            .. new[] { _nginx, _apache?.Process }.OfType<ManagedProcess>().Concat(web).Select(process => (Web, process, (Endpoint?)null)),
            .. _services.Values.Select(item => ("service", item.Process, item.Endpoint)),
            .. _workers.Values.Select(item => ("worker", item.Process, (Endpoint?)null)),
            .. new[] { _tunnel }.OfType<ManagedProcess>().Select(process => (TunnelKind, process, (Endpoint?)null)),
        ];
    }

    private async Task ApplyLockedAsync()
    {
        UseSettings(home);
        _problems = [];
        _idle.Clear();
        try
        {
            _certificates.WriteBundle();
            var settings = home.LoadSettings();
            SynchroniseDns(settings);
            await SynchroniseServicesAsync(settings);
            Services.Publish(home, [.. _services.Values.Select(item => item.Endpoint!)]);

            var plan = Plan.Build(home);
            if (_share is not null && (_tunnel is { IsAlive: false } || AddressChanged(settings) || !IsWanted(Web, settings.WebAutostart) || plan.Sites.All(site => site.Site.Domain != _share.Domain)))
            {
                await StopTunnelAsync();
            }

            plan = plan with { Shared = _share?.Domain ?? "", Sites = AssignAppPorts(plan.Sites) };
            _problems.AddRange(plan.Problems);
            await SynchroniseWorkersAsync(plan);
            if (!IsWanted(Web, settings.WebAutostart))
            {
                await StopWebAsync();
                _plan = plan;
            }
            else if (plan.Server is not null || plan.Sites.Count > 0 || home.LoadServices().Count == 0)
            {
                await ApplyWebAsync(plan);
            }
        }
        catch (VhostelException exception)
        {
            _problems.Add(exception.Message);
            throw;
        }
        finally
        {
            _problems.ForEach(problem => log(Tr($"Problem: {problem}")));
            PublishState();
        }
    }

    /** <summary>Keeps the port of every project server for the whole run, so that a reload does not restart it.</summary> */
    private List<SitePlan> AssignAppPorts(List<SitePlan> sites)
    {
        var used = sites.Where(site => site.Site.UsesCommand).ToDictionary(site => site.Site.Domain, site => site.Site.Port);
        foreach (var domain in _appPorts.Keys.Where(domain => used.GetValueOrDefault(domain, -1) != 0).ToArray())
        {
            _appPorts.Remove(domain);
        }

        var taken = _appPorts.Values.Concat(used.Values).ToHashSet();
        foreach (var domain in used.Where(item => item.Value == 0 && !_appPorts.ContainsKey(item.Key)).Select(item => item.Key))
        {
            _appPorts[domain] = Ports.Allocate(AppServer.Address, AppServer.FirstPort, taken);
        }

        return [.. sites.Select(site => site.Site.UsesCommand ? site with { AppPort = site.Site.Port == 0 ? _appPorts[site.Site.Domain] : site.Site.Port } : site)];
    }

    private void PublishState() => _state = new State(_plan, _front, Active(), [.. _idle], _problems, _share);

    /** <summary>Decides whether an item runs: an explicit command wins over its autostart setting.</summary> */
    private bool IsWanted(string name, bool autostart, bool followChanges = false)
    {
        if (!_wanted.TryGetValue(name, out var entry) || (followChanges && entry.Autostart != autostart))
        {
            entry = (only is null ? autostart : name == only, false, autostart);
        }
        else if (autostart && entry is { Explicit: false, Autostart: false })
        {
            // Something started to need the item. The opposite change does not stop what already runs.
            entry.Run = true;
        }

        _wanted[name] = entry with { Autostart = autostart };
        return entry.Run;
    }

    /** <summary>Answers local names only while Windows is told to ask this program for them.</summary> */
    private void SynchroniseDns(Settings settings)
    {
        var wanted = LocalDns.IsRegistered(settings.Address, settings.Tld);
        if (_dns is not null && (!wanted || _dns.Address != settings.Address || _dns.Tld != settings.Tld))
        {
            _dns.Dispose();
            _dns = null;
        }

        if (wanted && _dns is null)
        {
            try
            {
                _dns = new LocalDns(settings.Address, settings.Tld);
            }
            catch (VhostelException exception)
            {
                _problems.Add(exception.Message);
            }
        }
    }

    private async Task SynchroniseServicesAsync(Settings settings)
    {
        var store = new RuntimeStore(home);
        var recipes = home.LoadRecipes();
        var services = home.LoadServices();
        var sites = home.LoadValidSites();
        foreach (var name in _services.Keys.Except(services.Select(service => service.Name)).ToArray())
        {
            await _services[name].Process.DisposeAsync();
            _services.Remove(name);
            _wanted.Remove(name);
        }

        foreach (var service in services)
        {
            var running = _services.GetValueOrDefault(service.Name);
            try
            {
                var wanted = IsWanted(service.Name, Services.StartsAutomatically(service, sites));
                var definition = Services.Definition(recipes, service);
                var runtime = DataFiles.Resolve(home, store, recipes[service.Component], service);
                var address = service.Address == "" ? settings.Address : service.Address;
                var key = Home.Hash(string.Join('\n', runtime.Directory, address, service.Port, service.WebPort, service.Password, service.Args, service.Config, Home.Serialize(definition)));
                if (wanted && running?.Key == key && running.Process.State != ProcessState.Failed)
                {
                    continue;
                }

                if (running is not null)
                {
                    await running.Process.DisposeAsync();
                    _services.Remove(service.Name);
                }

                if (!wanted)
                {
                    _idle.Add(new ProcessSnapshot(service.Name, "service", "stopped", 0, 0, "", null));
                    continue;
                }

                var taken = _services.Values.SelectMany(item => new[] { item.Endpoint!.Port, item.Endpoint.WebPort }).ToHashSet();
                var endpoint = new Endpoint(
                    service.Name, service.Component, runtime.Version, definition.Scheme, address,
                    ChoosePort(service.Name, address, service.Port == 0 ? definition.Port : service.Port, taken),
                    definition.WebPort == 0 ? 0 : ChoosePort(service.Name, address, service.WebPort == 0 ? definition.WebPort : service.WebPort, taken),
                    service.Password);
                var process = new ManagedProcess(Services.Prepare(home, definition, service, runtime, endpoint), Path.Combine(home.Logs, service.Name + ".log"));
                _services[service.Name] = new Running(key, process, endpoint);
            }
            catch (VhostelException exception)
            {
                _problems.Add($"{service.Name}: {exception.Message}");
                if (!_services.ContainsKey(service.Name))
                {
                    _idle.Add(new ProcessSnapshot(service.Name, "service", "failed", 0, 0, exception.Message, null));
                }
            }
        }
    }

    private int ChoosePort(string name, string address, int preferred, HashSet<int> taken)
    {
        var port = Ports.Allocate(address, preferred, taken);
        if (port != preferred)
        {
            log(Tr($"{name}: port {preferred} jest zajęty ({Ports.Owner(preferred)}). Używam portu {port}."));
        }

        return port;
    }

    private async Task StopWebAsync()
    {
        if (_nginx is not null)
        {
            await _nginx.DisposeAsync();
            _nginx = null;
        }

        await StopApacheAsync();
        await StopPoolsAsync(_pools.Values);
        _pools.Clear();
        _front = null;
    }

    private async Task StopApacheAsync()
    {
        if (_apache is not null)
        {
            await _apache.Process.DisposeAsync();
            _apache = null;
        }

        await FinishRetiringAsync();
    }

    /**
     * <summary>
     * Starts Apache with a changed configuration next to the running one, on ports of its own, so that
     * a server that fails to start never replaces a working one. Returns null when no site needs Apache.
     * </summary>
     */
    private async Task<RunningApache?> StartApacheAsync(Plan plan, FrontPorts front, Dictionary<string, int[]> pools)
    {
        if (!plan.ApacheSites.Any())
        {
            return null;
        }

        string Render((int Http, int Https) own) =>
            ApacheConfig.Main(home, plan, front, new FrontPorts(own.Http, own.Https), pools, _certificates);

        if (_apache is { Process.IsAlive: true } current && Render(current.Ports) == current.Configuration)
        {
            return current;
        }

        var address = plan.Settings.Address;
        // nginx may not have bound its ports yet.
        var taken = new HashSet<int> { front.Http, front.Https, _sharePort };
        var ports = (Http: Ports.Allocate(address, FirstApachePort, taken), Https: Ports.Allocate(address, FirstApachePort, taken));
        var text = Render(ports);
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(home.Generated, "apache")).FullName, $"httpd-{ports.Http}.conf");
        File.WriteAllText(file, text);
        var program = Path.Combine(plan.Apache!.Directory, "Apache24", "bin", "httpd.exe");
        var arguments = $"-f \"{Validation.ConfigPath(file)}\"";
        var (code, output) = RuntimeStore.Execute(program, "-t " + arguments, home.Run);
        if (code != 0)
        {
            throw new VhostelException($"Apache odrzucił konfigurację, poprzednia pozostaje bez zmian:\n{output}");
        }

        var process = new ManagedProcess(
            new ProcessSpec("apache", program, arguments, home.Run, new Dictionary<string, string>(), RestartPolicy.Always) { Graceful = true },
            Path.Combine(home.Logs, "apache.log"));
        try
        {
            await Ports.WaitUntilOpenAsync(address, ports.Http, StartTimeout, () => process.IsAlive, "Apache");
        }
        catch
        {
            await process.DisposeAsync();
            throw;
        }

        return new RunningApache(process, text, ports);
    }

    /** <summary>Lets replaced processes finish their requests without delaying other commands.</summary> */
    private void Retire(IEnumerable<ManagedProcess> processes, Func<bool> isBusy)
    {
        var token = _hurry.Token;
        ManagedProcess[] old = [.. processes];
        _retiring.RemoveAll(task => task.IsCompleted);
        _retiring.Add(Task.Run(async () =>
        {
            try
            {
                // nginx needs a moment to direct new requests to the replacement.
                await Task.Delay(1000, token);
                for (var watch = Stopwatch.StartNew(); isBusy() && watch.Elapsed < RetirementTimeout;)
                {
                    await Task.Delay(250, token);
                }
            }
            catch (OperationCanceledException)
            {
                // The web server is being stopped, so nothing is left to wait for.
            }

            await Task.WhenAll(old.Select(process => process.DisposeAsync().AsTask()));
        }));
    }

    private async Task FinishRetiringAsync()
    {
        await _hurry.CancelAsync();
        await Task.WhenAll(_retiring);
        _retiring.Clear();
        _hurry.Dispose();
        _hurry = new CancellationTokenSource();
    }

    private async Task ApplyWebAsync(Plan plan)
    {
        var restartNginx = _nginx is not { IsAlive: true } || _nginxDirectory != plan.Nginx.Directory || AddressChanged(plan.Settings);
        if (restartNginx && _nginx is not null)
        {
            await _nginx.DisposeAsync();
            _nginx = null;
        }

        var address = plan.Settings.Address;
        var front = restartNginx || _front is null
            ? new FrontPorts(
                Ports.Choose(address, plan.Settings.HttpPort, plan.Settings.FallbackHttpPort, log),
                Ports.Choose(address, plan.Settings.HttpsPort, plan.Settings.FallbackHttpsPort, log))
            : _front;
        front = front with { Share = _sharePort, Generation = Guid.NewGuid().ToString("N") };
        RunningApache? apache = null;
        var started = new Dictionary<string, RunningPool>();
        try
        {
            StartPools(plan, started);
            await Task.WhenAll(started.SelectMany(pool => pool.Value.Ports.Select((port, index) =>
                Ports.WaitUntilOpenAsync(address, port, StartTimeout, () => pool.Value.Processes[index].IsAlive, pool.Value.Processes[index].Name))));

            var ports = _pools.Where(pool => !started.ContainsKey(pool.Key)).Concat(started).ToDictionary(pool => pool.Key, pool => pool.Value.Ports);
            try
            {
                apache = await StartApacheAsync(plan, front, ports);
            }
            catch (VhostelException exception) when (_nginx is null || _apache is not { Process.IsAlive: true })
            {
                // Without a working predecessor to keep, sites served by nginx alone must not suffer.
                _problems.Add(ApacheProblem + exception.Message);
            }

            front = front with { Apache = apache?.Ports ?? (FirstApachePort, FirstApachePort + 1) };
            front = front with { Panels = PanelPorts(plan, front, restartNginx ? null : _front) };
            PublishNginxConfig(plan, front, ports);
        }
        catch
        {
            if (apache is not null && apache != _apache)
            {
                await apache.Process.DisposeAsync();
            }

            await StopPoolsAsync(started.Values);
            throw;
        }

        var replaced = started.Keys.Where(_pools.ContainsKey).Select(key => _pools[key]).ToList();
        foreach (var (key, pool) in started)
        {
            _pools[key] = pool;
        }

        var previous = _apache;
        _apache = apache;
        if (restartNginx)
        {
            await StartNginxAsync(plan, front);
        }
        else
        {
            RunNginx(plan.Nginx, NginxArguments(CurrentConfig) + " -s reload");
            if (!await IsInEffectAsync(address, front))
            {
                // The processes used by the old configuration are about to end, so nginx must not keep it.
                await _nginx!.DisposeAsync();
                await StartNginxAsync(plan, front);
            }
        }

        if (previous is not null && previous != apache)
        {
            Retire([previous.Process], () => false);
        }

        _front = front;
        _plan = plan;
        RemoveUnusedPools(plan, replaced);
    }

    /**
     * <summary>
     * The previous nginx process keeps accepting connections for a moment after a reload. Waiting for the new one means
     * that a command is finished only when its effect is visible.
     * </summary>
     */
    private async Task<bool> IsInEffectAsync(string address, FrontPorts front)
    {
        // Both processes may answer alternately, so a single response proves nothing.
        const int required = 4;
        if (!home.LoadTemplate("nginx.conf.tpl").Contains("{{generation}}", StringComparison.Ordinal))
        {
            return true;
        }

        var limit = Stopwatch.StartNew();
        var matching = 0;
        while (matching < required && limit.Elapsed < StartTimeout)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://{address}:{front.Http}/.vhostel");
            request.Headers.Host = "vhostel.invalid";
            request.Headers.ConnectionClose = true;
            try
            {
                using var response = await GenerationClient.SendAsync(request);
                matching = await response.Content.ReadAsStringAsync() == front.Generation ? matching + 1 : 0;
            }
            catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
            {
                matching = 0;
            }

            await Task.Delay(40);
        }

        return matching == required;
    }

    private async Task StartNginxAsync(Plan plan, FrontPorts front)
    {
        var nginx = new ManagedProcess(
            new ProcessSpec("nginx", Path.Combine(plan.Nginx.Directory, "nginx.exe"), NginxArguments(CurrentConfig), home.Run, new Dictionary<string, string>(), RestartPolicy.Always),
            Path.Combine(home.Logs, "nginx.log"));
        (_nginx, _nginxDirectory) = (nginx, plan.Nginx.Directory);
        await Ports.WaitUntilOpenAsync(plan.Settings.Address, front.Http, StartTimeout, () => nginx.IsAlive, "nginx");
    }

    /** <summary>An occupied port must not stop nginx, therefore the panel keeps only its domain then.</summary> */
    private Dictionary<string, int> PanelPorts(Plan plan, FrontPorts front, FrontPorts? current)
    {
        var settings = plan.Settings;
        var result = new Dictionary<string, int>();
        foreach (var (id, port) in new[] { ("phpmyadmin", settings.PhpMyAdminPort), ("adminer", settings.AdminerPort) })
        {
            var domain = $"{id}.{settings.Tld}";
            if (port == 0 || plan.Sites.All(site => site.Site.Domain != domain))
            {
                continue;
            }

            if (port != front.Http && port != front.Https && (current?.Panels.Values.Contains(port) == true || Ports.IsFree(settings.Address, port)))
            {
                result[domain] = port;
            }
            else
            {
                _problems.Add($"{domain}: " + Tr($"Port {port} zajmuje {Ports.Owner(port)}. Panel działa tylko pod swoją domeną."));
            }
        }

        return result;
    }

    private bool AddressChanged(Settings settings) =>
        _plan is { Settings: var old } && (old.Address, old.HttpPort, old.HttpsPort, old.FallbackHttpPort, old.FallbackHttpsPort)
            != (settings.Address, settings.HttpPort, settings.HttpsPort, settings.FallbackHttpPort, settings.FallbackHttpsPort);

    /** <summary>Pools keep the idle time from their start; a failed one would never answer again.</summary> */
    private static bool IsOutdated(RunningPool pool, Settings settings) =>
        pool.IdleMinutes != settings.PhpIdleMinutes || pool.Processes.Any(process => process.State == ProcessState.Failed);

    private void StartPools(Plan plan, Dictionary<string, RunningPool> started)
    {
        var taken = _pools.Values.SelectMany(pool => pool.Ports).Append(_sharePort).ToHashSet();
        foreach (var pool in plan.Pools.Where(pool => !_pools.TryGetValue(pool.Key, out var running) || IsOutdated(running, plan.Settings)))
        {
            pool.WriteIni(home);
            var env = pool.ProcessEnvironment(home);
            env["PHP_FCGI_MAX_REQUESTS"] = "0";
            env["PHP_FCGI_CHILDREN"] = pool.ManagesWorkers ? pool.Workers.ToString() : "0";

            var ports = new int[pool.PortCount];
            var processes = new ManagedProcess[pool.PortCount];
            for (var index = 0; index < ports.Length; index++)
            {
                ports[index] = Ports.Allocate(plan.Settings.Address, plan.Settings.FirstPoolPort, taken);
                var name = $"php {pool.Php.Version} [{pool.Key[..6]}]" + (ports.Length > 1 ? $" #{index + 1}" : "");
                processes[index] = new ManagedProcess(
                    new ProcessSpec(name, Path.Combine(pool.Php.Directory, "php-cgi.exe"), $"-b {plan.Settings.Address}:{ports[index]}", home.Run, env, RestartPolicy.Always)
                    {
                        Ready = (plan.Settings.Address, ports[index]),
                        IdleAfter = plan.Settings.PhpIdleMinutes == 0 ? null : TimeSpan.FromMinutes(plan.Settings.PhpIdleMinutes),
                    },
                    Path.Combine(home.Logs, $"php-cgi-{pool.Key[..6]}-{index + 1}.log"));
            }

            started[pool.Key] = new RunningPool(ports, processes, plan.Settings.PhpIdleMinutes);
        }
    }

    /** <summary>Validates a freshly rendered configuration and only then replaces the active one.</summary> */
    private void PublishNginxConfig(Plan plan, FrontPorts front, Dictionary<string, int[]> ports)
    {
        // nginx requires these directories below its prefix before it reads the configuration.
        Directory.CreateDirectory(Path.Combine(home.Run, "logs"));
        Directory.CreateDirectory(Path.Combine(home.Run, "temp"));

        // Validation uses spare ports: nginx binds them even in test mode and would contend with the running instance.
        var taken = ports.Values.SelectMany(list => list).ToHashSet();
        var address = plan.Settings.Address;
        var spare = new FrontPorts(
            Ports.Allocate(address, plan.Settings.FirstPoolPort, taken),
            Ports.Allocate(address, plan.Settings.FirstPoolPort, taken))
        {
            Share = Ports.Allocate(address, plan.Settings.FirstPoolPort, taken),
            Apache = front.Apache,
        };
        var next = Path.Combine(home.Generated, "nginx-next");
        if (Directory.Exists(next))
        {
            Directory.Delete(next, true);
        }

        NginxConfig.Write(home, plan, spare, ports, _certificates, next);
        RunNginx(plan.Nginx, NginxArguments(next) + " -t");
        NginxConfig.Write(home, plan, front, ports, _certificates, next);
        if (Directory.Exists(CurrentConfig))
        {
            Directory.Delete(CurrentConfig, true);
        }

        Directory.Move(next, CurrentConfig);
    }

    /** <summary>Relative to the working directory, because nginx misreads non-ASCII characters in its arguments.</summary> */
    private string NginxArguments(string config) =>
        $"-p ./ -c \"{Validation.ConfigPath(Path.GetRelativePath(home.Run, config))}/nginx.conf\"";

    private void RunNginx(Runtime nginx, string arguments)
    {
        var (code, output) = RuntimeStore.Execute(Path.Combine(nginx.Directory, "nginx.exe"), arguments, home.Run);
        if (code != 0)
        {
            throw new VhostelException($"nginx odrzucił konfigurację, poprzednia pozostaje bez zmian:\n{output}");
        }
    }

    private void RemoveUnusedPools(Plan plan, List<RunningPool> replaced)
    {
        var used = plan.Pools.Select(pool => pool.Key).ToHashSet();
        foreach (var (key, pool) in _pools.Where(pool => !used.Contains(pool.Key)).ToArray())
        {
            _pools.Remove(key);
            replaced.Add(pool);
        }

        var address = plan.Settings.Address;
        foreach (var pool in replaced)
        {
            Retire(pool.Processes, () => pool.Ports.Any(port => Ports.HasClients(address, port)));
        }
    }

    private static Task StopPoolsAsync(IEnumerable<RunningPool> pools) =>
        Task.WhenAll(pools.SelectMany(pool => pool.Processes).Select(process => process.DisposeAsync().AsTask()));

    private async Task SynchroniseWorkersAsync(Plan plan)
    {
        var known = new HashSet<string>();
        foreach (var site in plan.Sites.Where(site => site.Site.Processes.Count > 0 || site.Site.UsesCommand))
        {
            site.Pool.WriteIni(home);
            var processes = site.Site.UsesCommand ? site.Site.Processes.Prepend(new(AppServer.ProcessName, AppServer.Process(site.Site))) : site.Site.Processes;
            foreach (var (name, process) in processes)
            {
                for (var copy = 1; copy <= process.Copies; copy++)
                {
                    var spec = Describe(site, name, process, copy);
                    known.Add(spec.Name);
                    var env = string.Join('\n', spec.Env.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key}={pair.Value}"));
                    var key = Home.Hash($"{spec.Arguments}|{spec.Directory}|{spec.Restart}|{env}");
                    var wanted = IsWanted(spec.Name, process.Autostart && site.Site.Autostart, followChanges: site.Site.Autostart);
                    var running = _workers.GetValueOrDefault(spec.Name);
                    if (wanted && running?.Key == key && running.Process.State != ProcessState.Failed)
                    {
                        continue;
                    }

                    if (running is not null)
                    {
                        await running.Process.DisposeAsync();
                        _workers.Remove(spec.Name);
                    }

                    if (wanted)
                    {
                        _workers[spec.Name] = new Running(key, new ManagedProcess(spec, Path.Combine(home.Logs, spec.Name.Replace('/', '-').Replace('#', '-') + ".log")));
                    }
                    else
                    {
                        _idle.Add(new ProcessSnapshot(spec.Name, "worker", "stopped", 0, 0, "", null));
                    }
                }
            }
        }

        foreach (var name in _workers.Keys.Except(known).ToArray())
        {
            await _workers[name].Process.DisposeAsync();
            _workers.Remove(name);
            _wanted.Remove(name);
        }
    }

    private ProcessSpec Describe(SitePlan site, string name, ProcessConfig process, int copy)
    {
        var env = site.Pool.ProcessEnvironment(home);
        foreach (var (key, value) in process.Env)
        {
            env[key] = value;
        }

        var isServer = site.Site.UsesCommand && name == AppServer.ProcessName;
        if (isServer)
        {
            AppServer.AddEnvironment(env, site.Site, site.AppPort);
        }

        // The command interpreter resolves .cmd and .bat wrappers such as npm or composer.
        return new ProcessSpec(
            $"{site.Site.Domain}/{name}" + (process.Copies > 1 ? $"#{copy}" : ""),
            Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            $"/d /s /c \"{process.Command}\"",
            Path.GetFullPath(Path.Combine(site.Site.Path, process.Directory)),
            env,
            process.Restart)
        {
            Ready = isServer ? (AppServer.Address, site.AppPort) : null,
            ReadyOnAnyAddress = isServer,
            Prepare = isServer ? () => AppServer.Prepare(home, site) : null,
        };
    }

    private static string Describe(string state) => state switch
    {
        "sleeping" => Tr("uśpiony"),
        "starting" => Tr("startuje"),
        "running" => Tr("działa"),
        "waiting" => Tr("wznawianie"),
        "stopped" => Tr("zatrzymany"),
        _ => Tr("błąd"),
    };
}
