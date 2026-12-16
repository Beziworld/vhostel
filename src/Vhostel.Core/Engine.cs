using System.Text;

namespace Vhostel.Core;

public sealed record SiteSnapshot(string Domain, string Url, string DirectUrl, string Php, string Profile);

/** <summary>State of one process; Kind is web, worker or service.</summary> */
public sealed record ProcessSnapshot(string Name, string Kind, string State, int ProcessId, int Restarts, string Error, Endpoint? Endpoint);

public sealed record Snapshot(bool Web, List<SiteSnapshot> Sites, List<ProcessSnapshot> Processes, List<string> Problems);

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

    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(15);

    private sealed record RunningPool(int[] Ports, ManagedProcess[] Processes);

    private sealed record Running(string Key, ManagedProcess Process, Endpoint? Endpoint = null);

    /** <summary>Everything needed for reporting, replaced as a whole so that readers need no lock.</summary> */
    private sealed record State(Plan? Plan, FrontPorts? Front, List<(string Kind, ManagedProcess Process, Endpoint? Endpoint)> Active, List<ProcessSnapshot> Idle, List<string> Problems);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, RunningPool> _pools = [];
    private readonly Dictionary<string, Running> _workers = [];
    private readonly Dictionary<string, Running> _services = [];
    private readonly Dictionary<string, (bool Run, bool Autostart)> _wanted = [];
    private readonly List<ProcessSnapshot> _idle = [];
    private readonly Certificates _certificates = new(home);
    private volatile State _state = new(null, null, [], [], []);
    private List<string> _problems = [];
    private ManagedProcess? _nginx;
    private string _nginxDirectory = "";
    private FrontPorts? _front;
    private Plan? _plan;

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

            _wanted[name] = (action != "stop", _wanted.GetValueOrDefault(name).Autostart);
            try
            {
                await ApplyLockedAsync();
            }
            catch (VhostelException exception) when (name != Web)
            {
                // A faulty site is reported on its own and must not disguise the result for another service.
                log(Tr($"Błąd: {exception.Message}"));
            }

            if (action != "stop" && _problems.Find(problem => problem.StartsWith(name + ":", StringComparison.Ordinal)) is { } problem)
            {
                throw new VhostelException(problem);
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
            foreach (var name in _wanted.Where(item => item.Value is { Run: false, Autostart: true }).Select(item => item.Key).ToArray())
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

    public string Status()
    {
        var snapshot = Snapshot();
        var text = new StringBuilder();
        foreach (var site in snapshot.Sites)
        {
            text.AppendLine($"{site.Url,-40} {site.DirectUrl,-24} PHP {site.Php,-8} {site.Profile}");
        }

        text.AppendLine();
        foreach (var process in snapshot.Processes)
        {
            var endpoint = process.Endpoint is { } e ? $"{e.Address}:{e.Port}" : "";
            text.AppendLine($"{process.Name,-40} {Describe(process.State),-12} PID {process.ProcessId,-7} {Tr("wznowienia")}: {process.Restarts,-3} {endpoint} {process.Error}".TrimEnd());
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
            ? plan.Sites.Select(site => new SiteSnapshot(site.Site.Domain, Url(site.Site, front), $"http://{site.DirectAddress}" + (front.Http == 80 ? "" : $":{front.Http}"), site.Pool.Php.Version, site.Profile.Id)).ToList()
            : [];
        var processes = state.Active.Select(item => new ProcessSnapshot(
            item.Process.Name, item.Kind, item.Process.State.ToString().ToLowerInvariant(), item.Process.ProcessId, item.Process.Restarts, item.Process.Error, item.Endpoint));
        return new Snapshot(state.Front is not null, sites, [.. processes, .. state.Idle], state.Problems);
    }

    public static string Url(SiteConfig site, FrontPorts ports)
    {
        var (scheme, port, standard) = site.Https ? ("https", ports.Https, 443) : ("http", ports.Http, 80);
        return $"{scheme}://{site.Domain}{(port == standard ? "" : $":{port}")}";
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        await Task.WhenAll(Active().Select(item => item.Process.DisposeAsync().AsTask()));
        _gate.Dispose();
    }

    private List<(string Kind, ManagedProcess Process, Endpoint? Endpoint)> Active()
    {
        var web = _pools.Values.SelectMany(pool => pool.Processes);
        return
        [
            .. (_nginx is null ? web : web.Prepend(_nginx)).Select(process => (Web, process, (Endpoint?)null)),
            .. _services.Values.Select(item => ("service", item.Process, item.Endpoint)),
            .. _workers.Values.Select(item => ("worker", item.Process, (Endpoint?)null)),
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
            await SynchroniseServicesAsync(settings);
            Services.Publish(home, [.. _services.Values.Select(item => item.Endpoint!)]);

            var plan = Plan.Build(home);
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
            _state = new State(_plan, _front, Active(), [.. _idle], _problems);
        }
    }

    /** <summary>Decides whether an item runs: an explicit command wins over its autostart setting.</summary> */
    private bool IsWanted(string name, bool autostart, bool followChanges = false)
    {
        if (!_wanted.TryGetValue(name, out var entry) || (followChanges && entry.Autostart != autostart))
        {
            entry = (only is null ? autostart : name == only, autostart);
        }

        _wanted[name] = (entry.Run, autostart);
        return entry.Run;
    }

    private async Task SynchroniseServicesAsync(Settings settings)
    {
        var store = new RuntimeStore(home);
        var recipes = home.LoadRecipes();
        var services = home.LoadServices();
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
                var wanted = IsWanted(service.Name, service.Autostart);
                var definition = Services.Definition(recipes, service);
                var runtime = store.Resolve(service.Component, service.Version);
                var address = service.Address == "" ? settings.Address : service.Address;
                var key = Home.Hash(string.Join('\n', runtime.Directory, address, service.Port, service.WebPort, service.Password, service.Args, service.Config, Home.Serialize(definition)));
                if (wanted && running?.Key == key)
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

        await StopPoolsAsync(_pools.Values);
        _pools.Clear();
        _front = null;
    }

    private async Task ApplyWebAsync(Plan plan)
    {
        if (_plan is { Settings.PhpIdleMinutes: var idle } && idle != plan.Settings.PhpIdleMinutes)
        {
            // Pools keep the setting from their start, therefore the change requires new ones.
            await StopPoolsAsync(_pools.Values);
            _pools.Clear();
        }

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

        var started = new Dictionary<string, RunningPool>();
        try
        {
            StartPools(plan, started);
            await Task.WhenAll(started.SelectMany(pool => pool.Value.Ports.Select((port, index) =>
                Ports.WaitUntilOpenAsync(address, port, StartTimeout, () => pool.Value.Processes[index].IsAlive, pool.Value.Processes[index].Name))));

            var ports = _pools.Concat(started).ToDictionary(pool => pool.Key, pool => pool.Value.Ports);
            PublishNginxConfig(plan, front, ports);
        }
        catch
        {
            await StopPoolsAsync(started.Values);
            throw;
        }

        foreach (var (key, pool) in started)
        {
            _pools[key] = pool;
        }

        if (restartNginx)
        {
            _nginx = new ManagedProcess(
                new ProcessSpec("nginx", Path.Combine(plan.Nginx.Directory, "nginx.exe"), NginxArguments(CurrentConfig), home.Run, new Dictionary<string, string>(), RestartPolicy.Always),
                Path.Combine(home.Logs, "nginx.log"));
            _nginxDirectory = plan.Nginx.Directory;
            await Ports.WaitUntilOpenAsync(address, front.Http, StartTimeout, () => _nginx.IsAlive, "nginx");
        }
        else
        {
            RunNginx(plan.Nginx, NginxArguments(CurrentConfig) + " -s reload");
        }

        _front = front;
        _plan = plan;
        await RemoveUnusedPoolsAsync(plan);
    }

    private bool AddressChanged(Settings settings) =>
        _plan is { Settings: var old } && (old.Address, old.HttpPort, old.HttpsPort, old.FallbackHttpPort, old.FallbackHttpsPort)
            != (settings.Address, settings.HttpPort, settings.HttpsPort, settings.FallbackHttpPort, settings.FallbackHttpsPort);

    private void StartPools(Plan plan, Dictionary<string, RunningPool> started)
    {
        var taken = _pools.Values.SelectMany(pool => pool.Ports).ToHashSet();
        foreach (var pool in plan.Pools.Where(pool => !_pools.ContainsKey(pool.Key)))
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

            started[pool.Key] = new RunningPool(ports, processes);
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
            Ports.Allocate(address, plan.Settings.FirstPoolPort, taken));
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

    private async Task RemoveUnusedPoolsAsync(Plan plan)
    {
        var used = plan.Pools.Select(pool => pool.Key).ToHashSet();
        var unused = _pools.Where(pool => !used.Contains(pool.Key)).ToArray();
        if (unused.Length == 0)
        {
            return;
        }

        // Requests accepted before the switch get a moment to finish.
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        await StopPoolsAsync(unused.Select(pool => pool.Value));
        foreach (var (key, _) in unused)
        {
            _pools.Remove(key);
        }
    }

    private static Task StopPoolsAsync(IEnumerable<RunningPool> pools) =>
        Task.WhenAll(pools.SelectMany(pool => pool.Processes).Select(process => process.DisposeAsync().AsTask()));

    private async Task SynchroniseWorkersAsync(Plan plan)
    {
        var known = new HashSet<string>();
        foreach (var site in plan.Sites.Where(site => site.Site.Processes.Count > 0))
        {
            site.Pool.WriteIni(home);
            foreach (var (name, process) in site.Site.Processes)
            {
                for (var copy = 1; copy <= process.Copies; copy++)
                {
                    var spec = Describe(site, name, process, copy);
                    known.Add(spec.Name);
                    var env = string.Join('\n', spec.Env.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key}={pair.Value}"));
                    var key = Home.Hash($"{spec.Arguments}|{spec.Directory}|{spec.Restart}|{env}");
                    var wanted = IsWanted(spec.Name, process.Autostart, followChanges: true);
                    var running = _workers.GetValueOrDefault(spec.Name);
                    if (wanted && running?.Key == key)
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

        // The command interpreter resolves .cmd and .bat wrappers such as npm or composer.
        return new ProcessSpec(
            $"{site.Site.Domain}/{name}" + (process.Copies > 1 ? $"#{copy}" : ""),
            Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            $"/d /s /c \"{process.Command}\"",
            Path.GetFullPath(Path.Combine(site.Site.Path, process.Directory)),
            env,
            process.Restart);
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
