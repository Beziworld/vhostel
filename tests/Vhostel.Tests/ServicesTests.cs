using System.Diagnostics;
using Vhostel.Core;

namespace Vhostel.Tests;

public sealed class ServicesTests : IAsyncLifetime
{
    private const string FakeRecipe = """
        id: fakedb
        name: Fake
        detect:
          file: version.txt
          pattern: 'v(\d+\.\d+\.\d+)'
        service:
          scheme: mysql
          port: 39210
          perLine: true
          run:
            file: C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe
            args: '-NoProfile -Command "$l=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Parse(''{{address}}''),{{port}});$l.Start();while($true){Start-Sleep -Milliseconds 100}"'
          configFile: fake.ini
          config: |
            port={{port}}
            {{user}}
        """;

    private readonly string _root = Path.Combine(AppContext.BaseDirectory, "svc-" + Guid.NewGuid().ToString("N"));
    private Home _home = null!;
    private Operations _operations = null!;

    public async Task InitializeAsync()
    {
        _home = new Home(_root);
        _operations = new Operations(_home);
        Directory.CreateDirectory(Path.Combine(_root, "recipes"));
        File.WriteAllText(Path.Combine(_root, "recipes", "fakedb.yml"), FakeRecipe);
        await ImportAsync("1.2.3");
    }

    public Task DisposeAsync()
    {
        Directory.Delete(_root, true);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Every_release_line_gets_its_own_service()
    {
        await ImportAsync("1.2.9");
        await ImportAsync("2.0.1");

        Assert.Equal([("fakedb", "1.2"), ("fakedb-2-0", "2.0")], _home.LoadServices().Select(service => (service.Name, service.Version)));
    }

    [Fact]
    public async Task Data_is_never_opened_by_another_release_line()
    {
        await using (var engine = new Engine(_home, _ => { }))
        {
            await engine.ApplyAsync();
            await WaitAsync(engine, "running");
        }

        Assert.Equal("1.2.3", DataFiles.Version(_home, "fakedb"));
        await ImportAsync("2.0.1");
        var recipe = _home.LoadRecipes()["fakedb"];
        string Version(string wanted) => DataFiles.Resolve(_home, new RuntimeStore(_home), recipe, new ServiceConfig { Name = "fakedb", Component = "fakedb", Version = wanted }).Version;
        Assert.Equal("1.2.3", Version("1.2"));
        Assert.Equal("1.2.3", Version(""));
        Assert.Contains("1.2.3", Assert.Throws<VhostelException>(() => Version("2.0")).Message);
    }

    [Theory]
    [InlineData("PG_VERSION", "17\n", "17")]
    [InlineData("mariadb_upgrade_info", "10.11.6-MariaDB", "10.11.6")]
    [InlineData("mysql_upgrade_history", "{\"upgrade_history\":[{\"version\":\"8.0.40\"},{\"version\":\"8.4.3\"}]}", "8.4.3")]
    public void Version_of_older_data_is_read_from_the_notes_of_the_server(string file, string content, string expected)
    {
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(_home.Data, "old")).FullName, file), content);
        Assert.Equal(expected, DataFiles.Version(_home, "old"));
    }

    [Fact]
    public async Task Service_is_started_stopped_and_restarted_without_a_web_server()
    {
        await using var engine = new Engine(_home, _ => { });
        await engine.ApplyAsync();
        var first = await WaitAsync(engine, "running");
        Assert.Equal(39210, first.Endpoint!.Port);

        await engine.ControlAsync("restart", "fakedb");
        var second = await WaitAsync(engine, "running");
        Assert.NotEqual(first.ProcessId, second.ProcessId);

        await engine.ControlAsync("stop", "fakedb");
        Assert.Equal("stopped", Find(engine).State);
        await engine.ApplyAsync();
        Assert.Equal("stopped", Find(engine).State);

        await engine.ControlAsync("start", "fakedb");
        await WaitAsync(engine, "running");
        await Assert.ThrowsAsync<VhostelException>(() => engine.ControlAsync("start", "unknown"));
    }

    [Fact]
    public async Task Autostart_setting_decides_about_the_first_start_only()
    {
        _operations.SetServiceAutostart("fakedb", false);
        await using var engine = new Engine(_home, _ => { });
        await engine.ApplyAsync();
        Assert.Equal("stopped", Find(engine).State);

        await engine.ControlAsync("start", "fakedb");
        var running = await WaitAsync(engine, "running");
        _operations.SetServiceAutostart("fakedb", true);
        await engine.ApplyAsync();
        Assert.Equal(running.ProcessId, Find(engine).ProcessId);
    }

    [Fact]
    public async Task Faulty_site_does_not_keep_services_from_starting()
    {
        File.WriteAllText(Path.Combine(_home.Sites, "broken.yml"), "domain: [");
        await using var engine = new Engine(_home, _ => { });
        await Assert.ThrowsAsync<VhostelException>(engine.ApplyAsync);
        var first = await WaitAsync(engine, "running");

        await engine.ControlAsync("restart", "fakedb");
        Assert.NotEqual(first.ProcessId, (await WaitAsync(engine, "running")).ProcessId);
    }

    [Fact]
    public async Task Starting_everything_uses_the_current_autostart_setting()
    {
        _operations.SetServiceAutostart("fakedb", false);
        await using var engine = new Engine(_home, _ => { });
        await engine.ApplyAsync();
        _operations.SetServiceAutostart("fakedb", true);

        await engine.StartAllAsync();

        await WaitAsync(engine, "running");
    }

    [Fact]
    public async Task Enabling_autostart_of_a_site_starts_its_service_but_respects_an_explicit_stop()
    {
        var site = Path.Combine(_home.Sites, "a.test.yml");
        var project = Directory.CreateDirectory(Path.Combine(_root, "project")).FullName;
        void Save(bool autostart) => File.WriteAllText(site, $"domain: a.test\npath: '{project}'\nenabled: true\nautostart: {(autostart ? "true" : "false")}\ndatabaseServer: fakedb\n");
        Save(false);
        await using var engine = new Engine(_home, _ => { });
        await ApplyServicesAsync(engine);
        Assert.Equal("stopped", Find(engine).State);

        Save(true);
        await ApplyServicesAsync(engine);
        await WaitAsync(engine, "running");

        await engine.ControlAsync("stop", "fakedb");
        Save(false);
        await ApplyServicesAsync(engine);
        Save(true);
        await ApplyServicesAsync(engine);
        Assert.Equal("stopped", Find(engine).State);
    }

    /** <summary>The test environment has no web server, which is reported after the services were handled.</summary> */
    private static async Task ApplyServicesAsync(Engine engine)
    {
        try
        {
            await engine.ApplyAsync();
        }
        catch (VhostelException)
        {
        }
    }

    [Fact]
    public async Task Failing_request_is_reported_and_does_not_end_the_channel()
    {
        using var stop = new CancellationTokenSource();
        using var instance = new Mutex(true, "Local\\vhostel-" + _home.Key);
        var server = ControlPipe.ServeAsync(_home, command => command == "fail" ? throw new UnauthorizedAccessException() : Task.FromResult("ok"), stop.Token);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            await Assert.ThrowsAsync<VhostelException>(() => ControlPipe.RequestAsync(_home, "fail"));
        }

        Assert.Equal("ok", await ControlPipe.RequestAsync(_home, "status"));
        await stop.CancelAsync();
        await server;
    }

    [Fact]
    public async Task Occupied_port_is_left_alone_and_the_next_one_is_used()
    {
        using var other = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Parse("127.77.0.1"), 39210);
        other.Start();
        await using var engine = new Engine(_home, _ => { });
        await engine.ApplyAsync();

        Assert.Equal(39211, (await WaitAsync(engine, "running")).Endpoint!.Port);
        Assert.Contains("39211", Services.PhpMyAdminConfig(_home, Services.Endpoints(_home)));
    }

    [Fact]
    public void Panel_without_servers_explains_what_is_missing() =>
        Assert.Contains("if (empty($cfg['Servers']))", Services.PhpMyAdminConfig(_home, []));

    [Fact]
    public void Ending_of_domains_is_limited_to_local_ones()
    {
        // A rule for the standard address may already exist in Windows of the developer.
        _operations.SaveSettings(Home.SetScalar(File.ReadAllText(_home.SettingsFile), "address", "127.77.9.9"));
        _operations.SetTld("local", "");
        Assert.Equal("local", _home.LoadSettings().Tld);
        Assert.Throws<VhostelException>(() => _operations.SetTld("com", ""));
        Assert.Equal("local", _home.LoadSettings().Tld);
    }

    [Fact]
    public void Cleared_log_is_written_from_its_beginning()
    {
        var path = Path.Combine(_home.Logs, "a.log");
        File.WriteAllText(path + ".1", "older");
        using var log = new LogFile(path);
        log.Write("first");
        Assert.True(LogFiles.Clear(_home, "a.log") > 5);
        Assert.Equal(0, new FileInfo(path).Length);
        Assert.False(File.Exists(path + ".1"));
        log.Write("second");
        Assert.EndsWith("second", Assert.Single(LogFile.Read(path)));
        Assert.DoesNotContain("\0", LogFile.Read(path)[0]);
        Assert.Throws<VhostelException>(() => LogFiles.Clear(_home, "..\\vhostel.yml"));
    }

    [Fact]
    public void Used_version_cannot_be_removed() =>
        Assert.Throws<VhostelException>(() => _operations.Uninstall(new RuntimeStore(_home).List("fakedb").Single()));

    [Fact]
    public async Task Console_program_finishes_on_request_instead_of_being_killed()
    {
        var log = Path.Combine(_home.Logs, "ping.log");
        var process = new ManagedProcess(
            new ProcessSpec("ping", "ping.exe", "-t 127.0.0.1", _root, new Dictionary<string, string>(), RestartPolicy.Always) { Graceful = true }, log);
        while (process.State != ProcessState.Running)
        {
            await Task.Delay(50);
        }

        await Task.Delay(1500);
        var watch = Stopwatch.StartNew();
        await process.DisposeAsync();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
        // Only an orderly exit prints the final statistics.
        Assert.Contains("%", File.ReadAllText(log));
    }

    [Fact]
    public void Every_bundled_recipe_renders_its_configuration()
    {
        var endpoint = new Endpoint("x", "x", "1", "x", "127.77.0.1", 1234, 5678, "");
        foreach (var recipe in _home.LoadRecipes().Values.Where(recipe => recipe is { BuiltIn: true, Service: not null }))
        {
            var spec = Services.Prepare(_home, recipe.Service!, new ServiceConfig { Name = recipe.Id, Component = recipe.Id }, new Runtime(recipe.Id, "1.0.0", _root, "", _root), endpoint);
            var config = Path.Combine(_home.Generated, "services", recipe.Id, recipe.Service!.ConfigFile);
            var text = spec.Arguments + (recipe.Service.ConfigFile == "" ? "" : File.ReadAllText(config));

            Assert.Contains("1234", text);
            Assert.Contains("127.77.0.1", text);
            Assert.DoesNotContain("{{", text);
        }
    }

    [Fact]
    public void Official_release_lists_are_parsed()
    {
        var mysql = RuntimeStore.MySqlCandidates("""[{"ref":"refs/tags/mysql-8.4.10"},{"ref":"refs/tags/mysql-8.4.9"},{"ref":"refs/tags/mysql-cluster-8.4.10"},{"ref":"refs/tags/mysql-5.1.1"}]""", _home.LoadRecipes()["mysql"]);
        Assert.Equal(["8.4.10", "8.4.9"], mysql.Select(offer => offer.Version).Distinct());
        Assert.Contains(mysql, offer => offer.Url.ToString() == "https://cdn.mysql.com/Downloads/MySQL-8.4/mysql-8.4.10-winx64.zip");

        var postgres = RuntimeStore.PostgreSqlCandidates("""[{"major":"17","latestMinor":"12","supported":true},{"major":"9.6","latestMinor":"24","supported":false}]""");
        Assert.Equal("17.12", Assert.Single(postgres.Select(offer => offer.Version).Distinct()));

        var mailpit = Assert.Single(RuntimeStore.ParseGitHubReleases("""[{"tag_name":"v1.2.3","prerelease":false,"assets":[{"name":"a.zip","digest":"sha256:ab","browser_download_url":"https://github.com/a.zip"}]},{"tag_name":"v2.0.0","prerelease":true,"assets":[]}]""", "^a"));
        Assert.Equal(("1.2.3", "ab"), (mailpit.Version, mailpit.Sha256));

        var maria = Assert.Single(RuntimeStore.ParseMariaDbLine("""{"releases":{"11.8.1":{"files":[{"file_name":"mariadb-11.8.1-winx64.zip","file_download_url":"http://downloads.mariadb.org/x.zip","checksum":{"sha256sum":"cd"}},{"file_name":"mariadb-11.8.1-winx64-debugsymbols.zip"}]}}}"""));
        Assert.Equal("https", maria.Url.Scheme);
    }

    [Fact]
    public void Service_must_listen_on_this_computer_only() =>
        Assert.Throws<VhostelException>(() => _operations.SaveService("fakedb", "component: fakedb\naddress: 0.0.0.0"));

    [Fact]
    public void Signature_check_accepts_microsoft_files_only()
    {
        Assert.False(SystemPackage.IsSignedByMicrosoft(Path.Combine(AppContext.BaseDirectory, "vhostel.exe")));
        Assert.False(SystemPackage.IsSignedByMicrosoft(Path.Combine(AppContext.BaseDirectory, "YamlDotNet.dll")));
    }

    [Fact]
    public void Autostart_command_reflects_the_selected_parts()
    {
        Assert.Null(_operations.AutostartCommand(new AutostartMode(false, false)));
        Assert.EndsWith(" --services --tray", _operations.AutostartCommand(new AutostartMode(true, true)));
    }

    private static ProcessSnapshot Find(Engine engine) => engine.Snapshot().Processes.Single(process => process.Name == "fakedb");

    private static async Task<ProcessSnapshot> WaitAsync(Engine engine, string state)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (Find(engine) is { } process && process.State == state)
            {
                return process;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"{Find(engine)}");
    }

    private async Task ImportAsync(string version)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_root, "source", version)).FullName;
        File.WriteAllText(Path.Combine(directory, "version.txt"), "v" + version);
        await _operations.ImportAsync(_home.LoadRecipes()["fakedb"], directory);
    }
}
