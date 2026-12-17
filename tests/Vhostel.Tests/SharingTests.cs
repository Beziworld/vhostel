using System.Text.Json;
using Vhostel.Core;

namespace Vhostel.Tests;

public sealed class SharingTests : IDisposable
{
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, "share-" + Guid.NewGuid().ToString("N"));
    private readonly Home _home;
    private readonly Operations _operations;

    public SharingTests()
    {
        _home = new Home(_root);
        _operations = new Operations(_home);
        AddRuntime("php", "8.4.1");
        AddRuntime("nginx", "1.29.0");
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void Public_address_is_read_from_the_agent()
    {
        Assert.Equal("https://a.ngrok-free.app", Tunnel.ParseAddress("""{"tunnels":[{"public_url":"http://a"},{"public_url":"https://a.ngrok-free.app"}]}"""));
        Assert.Null(Tunnel.ParseAddress("""{"tunnels":[]}"""));
    }

    [Fact]
    public void Token_is_stored_encrypted_and_validated()
    {
        const string token = "2abcDEF_0123456789abcdefghijkl";
        Assert.Throws<VhostelException>(() => Tunnel.Token(_home));
        Assert.Throws<VhostelException>(() => Tunnel.SaveToken(_home, "ngrok config add-authtoken x"));

        Tunnel.SaveToken(_home, $" {token}\r\n");

        Assert.Equal(token, Tunnel.Token(_home));
        Assert.DoesNotContain(token, File.ReadAllText(Path.Combine(_home.Root, "config", "ngrok.token")));
    }

    [Theory]
    [InlineData(".env", "DB_HOST=127.77.0.1\nDB_PORT=3307\nDB_DATABASE=\"shop\"\n", "127.77.0.1", 3307)]
    [InlineData("wp-config.php", "<?php\ndefine( 'DB_NAME', 'shop' );\ndefine( 'DB_HOST', '127.77.0.1:3308' );\n", "127.77.0.1", 3308)]
    [InlineData("configuration.php", "<?php\nclass JConfig {\n\tpublic $host = 'localhost';\n\tpublic $db = 'shop';\n}\n", "localhost", 3306)]
    public void Configured_database_of_an_application_is_recognized(string file, string content, string host, int port)
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "project")).FullName;
        Assert.Null(AppSettings.Database(project));
        File.WriteAllText(Path.Combine(project, file), content);

        Assert.Equal(new AppDatabase(file, host, port, "shop"), AppSettings.Database(project));
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(false, true, true, false)]
    public void Assigned_service_starts_only_for_a_site_that_needs_it(bool service, bool site, bool enabled, bool expected)
    {
        var config = new ServiceConfig { Name = "mariadb", Autostart = service };
        SiteConfig[] sites = [new() { Domain = "a.test", DatabaseServer = "mariadb", Autostart = site, Enabled = enabled }, new() { Domain = "b.test", RedisServer = "redis" }];

        Assert.Equal(expected, Services.StartsAutomatically(config, sites));
        Assert.Equal(service, Services.StartsAutomatically(config, []));
    }

    [Fact]
    public void Missing_key_is_added_after_the_document_marker()
    {
        Assert.Equal("---\nmcp: \"read\"\ntld: test\n", Home.SetScalar("---\ntld: test\n", "mcp", "read"));
        Assert.Equal("mcp: \"read\"\ntld: test\n", Home.SetScalar("tld: test\n", "mcp", "read"));
    }

    [Fact]
    public async Task Bad_arguments_do_not_end_the_agent_connection()
    {
        _operations.SetMcp("manage");
        var server = new McpServer(_home, "vhostel.exe");
        Assert.Contains("\"isError\":true", await server.HandleAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"add_site","arguments":{"path":""}}}"""));
        Assert.Contains("\"isError\":true", await server.HandleAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"read_log","arguments":{"name":"a.log","lines":99999999999}}}"""));

        File.WriteAllText(_home.SettingsFile, "mcp: [");
        Assert.Contains("\"tools\":[]", await server.HandleAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""));
    }

    [Fact]
    public void Checksum_is_found_among_other_algorithms()
    {
        var sha256 = new string('A', 64);
        var source = new Uri("https://example.test/a.txt");
        Assert.Equal(sha256, RuntimeStore.ParseChecksum($"SHA1:\n{new string('B', 40)}\nSHA256:\n{sha256}\nSHA512:\n{new string('C', 128)}\n", source));
        Assert.Throws<VhostelException>(() => RuntimeStore.ParseChecksum(new string('C', 128), source));
    }

    [Theory]
    [InlineData("{\"scripts\":{\"dev\":\"vite\"}}", "npm run dev -- --host 127.0.0.1 --port %PORT%")]
    [InlineData("{\"scripts\":{\"dev\":\"next dev --turbo\"}}", "npm run dev -- -H 127.0.0.1")]
    [InlineData("{\"scripts\":{\"start\":\"node index.js\"}}", "npm run start")]
    [InlineData("{\"scripts\":{\"build\":\"vite build\"}}", null)]
    [InlineData("broken", null)]
    public void Start_command_is_suggested_from_the_project(string package, string? expected)
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "front")).FullName;
        File.WriteAllText(Path.Combine(project, "package.json"), package);

        Assert.Equal(expected, AppServer.Suggest(project)?.Command);
        File.WriteAllText(Path.Combine(project, "index.php"), "");
        Assert.Null(AppServer.Suggest(project));
    }

    [Theory]
    [InlineData(".python-version", "3.12.4\n", "3.12")]
    [InlineData("runtime.txt", "python-3.11.9", "3.11")]
    [InlineData("pyproject.toml", "[project]\nrequires-python = \"~=3.13.0\"\n", "3.13")]
    [InlineData("pyproject.toml", "[project]\nrequires-python = \">=3.10\"\n", "")]
    public void Python_line_is_read_from_the_project(string file, string content, string expected)
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "py")).FullName;
        File.WriteAllText(Path.Combine(project, file), content);

        Assert.Equal(expected, PythonVersions.Requested(project).Version);
    }

    [Fact]
    public void Virtual_environment_protects_its_python_and_comes_first()
    {
        AddRuntime("python", "3.13.1");
        AddRuntime("python", "3.14.2");
        var project = Directory.CreateDirectory(Path.Combine(_root, "py")).FullName;
        File.WriteAllText(Path.Combine(project, "manage.py"), "");
        Assert.Equal("python", _operations.AddSite(project, "py.test").Site.Profile);
        _operations.SetTool("py.test", "python", "3.14");
        var store = new RuntimeStore(_home);
        Assert.Throws<VhostelException>(() => _operations.Uninstall(store.Resolve("python", "3.14")));

        var old = store.Resolve("python", "3.13");
        Directory.CreateDirectory(Path.Combine(project, ".venv"));
        File.WriteAllText(Path.Combine(project, ".venv", "pyvenv.cfg"), $"home = {old.Directory}\nversion = 3.13.1\n");
        Assert.Throws<VhostelException>(() => _operations.Uninstall(old));

        var pool = Plan.Build(_home).Sites.Single(site => site.Site.Domain == "py.test").Pool;
        Assert.StartsWith(Path.Combine(project, ".venv", "Scripts") + ";" + store.Resolve("python", "3.14").Directory, pool.Tools);
    }

    [Fact]
    public void Ports_are_changed_together_and_must_differ()
    {
        _operations.SetPorts(8080, 8443, 8081, 0);
        var settings = _home.LoadSettings();
        Assert.Equal((8080, 8443, 8081, 0), (settings.HttpPort, settings.HttpsPort, settings.PhpMyAdminPort, settings.AdminerPort));
        Assert.Throws<VhostelException>(() => _operations.SetPorts(8080, 8443, 8080, 0));
        Assert.Throws<VhostelException>(() => _operations.SetPorts(0, 8443, 0, 0));
    }

    [Fact]
    public void Panel_listens_on_its_own_port()
    {
        AddRuntime("phpmyadmin", "5.2.3");
        var plan = Plan.Build(_home);
        var site = plan.Sites.Single(item => item.Site.Domain == "phpmyadmin.test");
        var ports = new FrontPorts(80, 443) { Panels = new Dictionary<string, int> { ["phpmyadmin.test"] = 8081 } };
        Assert.Contains("listen 127.77.0.1:8081;", NginxConfig.Site(_home, plan, site, ports, null));
        Assert.DoesNotContain("8081", NginxConfig.Site(_home, plan, site, new FrontPorts(80, 443), null));
        Assert.Contains("~E_DEPRECATED", site.Pool.Ini);
    }

    [Fact]
    public void Explanation_of_error_403_does_not_depend_on_the_encoding() =>
        Assert.All(NginxConfig.Forbidden("a.test"), character => Assert.InRange(character, ' ', '~'));

    [Fact]
    public void Python_list_skips_previews_and_other_builds()
    {
        var (offers, next) = RuntimeStore.ParsePython("""
            {"versions":[{"id":"pythoncore-3.16-64","sort-version":"3.16.0a3","url":"https://www.python.org/a.zip"},
            {"id":"pythoncore-3.14t-64","sort-version":"3.14.1","url":"https://www.python.org/t.zip"},
            {"id":"pythoncore-3.14-64","sort-version":"3.14.1","url":"https://www.python.org/b.zip","hash":{"sha256":"ab"}}],"next":"older.json"}
            """, new Uri("https://www.python.org/ftp/python/index.json"));

        Assert.Equal([new Offer("3.14.1", new Uri("https://www.python.org/b.zip"), "ab")], offers);
        Assert.Equal("https://www.python.org/ftp/python/older.json", next!.ToString());
    }

    [Fact]
    public void Site_with_its_own_server_is_forwarded_without_php()
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "front")).FullName;
        File.WriteAllText(Path.Combine(project, "package.json"), "{\"scripts\":{\"dev\":\"vite\"},\"devDependencies\":{\"vite\":\"7\"}}");
        Assert.Equal("node", _operations.AddSite(project, "front.test").Site.Profile);
        Assert.True(AppServer.NeedsPackages(project));

        var plan = Plan.Build(_home);
        var site = plan.Sites.Single(item => item.Site.Domain == "front.test") with { AppPort = 8105 };
        var nginx = NginxConfig.Site(_home, plan, site, new FrontPorts(80, 443), null);

        Assert.DoesNotContain(site.Pool, plan.Pools);
        Assert.Contains("proxy_pass http://127.0.0.1:8105", nginx);
        Assert.DoesNotContain("{{", nginx);
        _operations.SetCommand("front.test", "npm run dev -- --name \"a b\" --port %PORT%", 3000);
        Assert.Equal(("npm run dev -- --name \"a b\" --port %PORT%", 3000), (_home.LoadSites().Single(item => item.Domain == "front.test") is var saved ? (saved.Command, saved.Port) : default));
        Assert.Throws<VhostelException>(() => _operations.SetCommand("front.test", "", 0));
    }

    [Fact]
    public void Apache_site_requires_the_server_and_is_forwarded_by_nginx()
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "wp")).FullName;
        File.WriteAllText(Path.Combine(project, ".htaccess"), "RewriteEngine On\n");
        Assert.Equal("apache", Plan.RecommendServer(project, "wordpress"));
        Assert.Equal("nginx", Plan.RecommendServer(project, "laravel"));
        Assert.Throws<VhostelException>(() => _operations.AddSite(project, "wp.test", server: "apache"));

        AddRuntime("apache", "2.4.72");
        _operations.AddSite(project, "wp.test", server: "apache");
        _home.CreateSite(new SiteConfig { Domain = "plain.test", Path = project });
        var plan = Plan.Build(_home);
        var ports = new FrontPorts(80, 443) { Apache = (8060, 8061) };
        var pools = plan.Sites.Select(site => site.Pool).DistinctBy(pool => pool.Key).ToDictionary(pool => pool.Key, _ => new[] { 9001, 9002 });

        var nginx = NginxConfig.Site(_home, plan, plan.Sites.Single(site => site.Site.Domain == "wp.test"), ports, null);
        var apache = ApacheConfig.Main(_home, plan, ports, new FrontPorts(8060, 8061), pools, new Certificates(_home));

        Assert.Contains("http://127.77.0.1:8060", nginx);
        Assert.DoesNotContain("@apache", nginx);
        _operations.SetServer("wp.test", "nginx+apache");
        plan = Plan.Build(_home) with { Shared = "wp.test" };
        var hybrid = NginxConfig.Site(_home, plan, plan.ApacheSites.Single(), ports, null);
        Assert.DoesNotContain("@apache", hybrid);
        hybrid = NginxConfig.Site(_home, plan with { Shared = "" }, plan.ApacheSites.Single(), ports, null);
        Assert.Contains("try_files $uri @apache", hybrid);
        Assert.DoesNotContain("real_ip_header", hybrid);
        hybrid = NginxConfig.Site(_home, plan, plan.ApacheSites.Single(), ports, null);
        Assert.Contains("real_ip_header X-Forwarded-For", hybrid);
        Assert.DoesNotContain("{{", hybrid);
        Assert.Contains("AllowOverride All", apache);
        Assert.Contains("BalancerMember \"fcgi://127.77.0.1:9002\"", apache);
        Assert.DoesNotContain("plain.test", apache);
        Assert.DoesNotContain("{{", apache.Replace("%{", ""));
        Assert.DoesNotContain("{{", nginx);
        Assert.Throws<VhostelException>(() => _operations.SaveSite("wp.test", $"path: '{project}'\nserver: iis\n"));
    }

    [Fact]
    public async Task Agent_sees_only_tools_of_its_level_and_cannot_raise_it()
    {
        var server = new McpServer(_home, "vhostel.exe");
        Assert.Empty(await ToolsAsync(server));

        _operations.SetMcp("read");
        var read = await ToolsAsync(server);
        Assert.Contains("status", read);
        Assert.DoesNotContain("add_site", read);
        Assert.True(await FailsAsync(server, "remove_site", new { domain = "a.test" }));
        Assert.False(await FailsAsync(server, "status", new { }));

        Services.Save(_home, new ServiceConfig { Name = "mariadb", Component = "mariadb", Password = "Qw3rty-zxc" });
        Assert.DoesNotContain("Qw3rty-zxc", await server.HandleAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"get_service_config","arguments":{"service":"mariadb"}}}"""));

        File.WriteAllText(_home.ServiceFile("mariadb"), "component: mariadb\npassword: |-\n  Qw3rty-zxc\nconfig: |\n  requirepass Qw3rty-zxc\n  port = 1\n");
        var service = await server.HandleAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"get_service_config","arguments":{"service":"mariadb"}}}""");
        Assert.DoesNotContain("Qw3rty-zxc", service);
        Assert.Contains("port = 1", service);

        File.WriteAllText(Path.Combine(_home.Sites, "env.test.yml"), $"domain: env.test\npath: '{_root}'\nenv:\n  APP_KEY: Qw3rty-zxc\n");
        var site = await server.HandleAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"get_site_config","arguments":{"domain":"env.test"}}}""");
        Assert.DoesNotContain("Qw3rty-zxc", site);
        Assert.Contains("APP_KEY", site);
        File.Delete(Path.Combine(_home.Sites, "env.test.yml"));

        _operations.SetMcp("full");
        Assert.Contains("share_site", await ToolsAsync(server));
        var settings = File.ReadAllText(_home.SettingsFile);
        Assert.True(await FailsAsync(server, "save_settings", new { yaml = Home.SetScalar(settings, "mcp", "manage") }));
        Assert.True(await FailsAsync(server, "read_log", new { name = "..\\vhostel.yml" }));
        Assert.Throws<VhostelException>(() => _operations.SetMcp("root"));
    }

    [Fact]
    public async Task Agent_protocol_answers_one_document_per_line()
    {
        var output = new StringWriter { NewLine = "\n" };
        await new McpServer(_home, "vhostel.exe").RunAsync(new StringReader("""
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}
            {"jsonrpc":"2.0","method":"notifications/initialized"}
            not json
            {"jsonrpc":"2.0","id":"x","method":"unknown"}
            """), output);

        var lines = output.ToString().TrimEnd('\n').Split('\n').Select(line => JsonDocument.Parse(line).RootElement).ToList();
        Assert.Equal(3, lines.Count);
        Assert.Equal("2025-06-18", lines[0].GetProperty("result").GetProperty("protocolVersion").GetString());
        Assert.Equal(-32700, lines[1].GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal("x", lines[2].GetProperty("id").GetString());
    }

    private static async Task<JsonElement> AskAsync(McpServer server, string method, object parameters) =>
        JsonDocument.Parse((await server.HandleAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters })))!).RootElement.GetProperty("result");

    private static async Task<List<string?>> ToolsAsync(McpServer server) =>
        (await AskAsync(server, "tools/list", new { })).GetProperty("tools").EnumerateArray().Select(tool => tool.GetProperty("name").GetString()).ToList();

    private static async Task<bool> FailsAsync(McpServer server, string name, object arguments) =>
        (await AskAsync(server, "tools/call", new { name, arguments })).GetProperty("isError").GetBoolean();

    private void AddRuntime(string id, string version)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_home.Runtimes, id, version)).FullName;
        Directory.CreateDirectory(Path.Combine(directory, "ext"));
        File.WriteAllText(Path.Combine(directory, "vhostel-runtime.yml"), $"id: {id}\nversion: \"{version}\"\n");
    }
}
