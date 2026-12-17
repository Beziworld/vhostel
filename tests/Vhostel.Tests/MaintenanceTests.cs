using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Vhostel.Core;

namespace Vhostel.Tests;

public sealed class MaintenanceTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("vhostel-").FullName;
    private readonly Home _home;

    public MaintenanceTests() => _home = new Home(Path.Combine(_directory, "home"));

    public void Dispose() => Directory.Delete(_directory, true);

    private static readonly Endpoint Server = new("mysql", "mysql", "8.4.0", "mysql", "127.77.0.1", 3307, 0, @"pa'ss\word");

    private static byte[] Question(string name, ushort type)
    {
        var bytes = new List<byte> { 0x12, 0x34, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in name.Split('.'))
        {
            bytes.Add((byte)label.Length);
            bytes.AddRange(Encoding.ASCII.GetBytes(label));
        }

        return [.. bytes, 0, (byte)(type >> 8), (byte)type, 0, 1];
    }

    [Fact]
    public void Local_names_receive_the_address_and_others_are_refused()
    {
        var address = IPAddress.Parse("127.77.0.1");
        var answer = LocalDns.Answer(Question("Any.Shop.test", 1), address, "test")!;
        Assert.Equal([0x12, 0x34], answer[..2]);
        Assert.Equal(0, answer[3] & 15);
        Assert.Equal(1, answer[7]);
        Assert.Equal([127, 77, 0, 1], answer[^4..]);

        var empty = LocalDns.Answer(Question("shop.test", 28), address, "test")!;
        Assert.Equal((0, 0), (empty[3] & 15, empty[7]));
        Assert.Equal(5, LocalDns.Answer(Question("example.com", 1), address, "test")![3] & 15);
        Assert.Equal(5, LocalDns.Answer(Question("shoptest", 1), address, "test")![3] & 15);
    }

    [Fact]
    public void Damaged_questions_are_ignored()
    {
        var question = Question("shop.test", 1);
        for (var length = 0; length < question.Length; length++)
        {
            Assert.Null(LocalDns.Answer(question.AsSpan(0, length), IPAddress.Loopback, "test"));
        }

        question[12] = 0xC0;
        Assert.Null(LocalDns.Answer(question, IPAddress.Loopback, "test"));
    }

    [Fact]
    public async Task Name_server_answers_over_the_network()
    {
        const int port = 45353;
        using var server = new LocalDns("127.77.0.9", "test", port);
        using var client = new UdpClient();
        client.Connect("127.77.0.9", port);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await client.SendAsync(Question("shop.test", 1));
            var answer = await client.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal([127, 77, 0, 9], answer.Buffer[^4..]);
        }
    }

    [Fact]
    public void Virtual_hosts_are_read_with_variables_and_without_comments()
    {
        var hosts = SiteImport.ParseVirtualHosts("""
            define ROOT "C:/laragon/www/shop"
            #<VirtualHost *:80>
            #  DocumentRoot "C:/old"
            #  ServerName old.test
            #</VirtualHost>
            <VirtualHost *:80>
                DocumentRoot "${ROOT}/public"
                ServerName shop.test
            </VirtualHost>
            <VirtualHost *:80>
                DocumentRoot C:/nameless
            </VirtualHost>
            """);
        Assert.Equal([("shop.test", "C:/laragon/www/shop/public")], hosts);
    }

    [Fact]
    public void Sites_of_another_environment_are_found_once()
    {
        var xampp = Path.Combine(_directory, "xampp");
        var shop = Directory.CreateDirectory(Path.Combine(xampp, "htdocs", "My Shop")).FullName;
        File.WriteAllText(Path.Combine(shop, "index.php"), "");
        var blog = Directory.CreateDirectory(Path.Combine(xampp, "htdocs", "blog", "public")).Parent!.FullName;
        File.WriteAllText(Path.Combine(blog, "composer.json"), "{}");
        File.WriteAllText(Path.Combine(blog, "public", "index.php"), "");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(xampp, "htdocs", "dashboard")).FullName, "index.php"), "");
        var extra = Directory.CreateDirectory(Path.Combine(xampp, "apache", "conf", "extra")).FullName;
        File.WriteAllText(Path.Combine(extra, "httpd-vhosts.conf"), $"<VirtualHost *:80>\nServerName blog.local\nDocumentRoot \"{blog.Replace('\\', '/')}/public\"\n</VirtualHost>");

        var found = SiteImport.Find(_home, [xampp]);
        Assert.Equal([new FoundSite("xampp", "blog.local", blog, "public"), new FoundSite("xampp", "my-shop.test", shop, ".")], found);

        _home.CreateSite(new SiteConfig { Domain = "other.test", Path = shop });
        Assert.DoesNotContain(SiteImport.Find(_home, [xampp]), site => site.Path == shop);
    }

    [Fact]
    public void Updates_stay_in_the_installed_line()
    {
        var recipes = _home.LoadRecipes();
        Assert.Equal([new ComponentUpdate("php", "PHP", "8.4.2", "8.4.9")], Updates.Compare(recipes["php"], ["8.4.1", "8.4.2", "8.5.0"], ["8.6.0", "8.5.0", "8.4.9"]));
        Assert.Equal("17.6", Assert.Single(Updates.Compare(recipes["postgresql"], ["17.5"], ["18.1", "17.6"])).Available);
        Assert.Equal("1.30.0", Assert.Single(Updates.Compare(recipes["nginx"], ["1.28.0"], ["1.30.0"])).Available);
        Assert.Empty(Updates.Compare(recipes["nginx"], ["1.30.0"], ["1.28.0"]));
    }

    [Fact]
    public void Updates_concern_only_those_who_follow_the_line()
    {
        var update = new ComponentUpdate("php", "PHP", "7.4.30", "7.4.33");
        Assert.Equal("old.test", Updates.ForUsers(update, [("old.test", "7.4"), ("new.test", "8.5"), ("fixed.test", "7.4.30")])?.Users);
        Assert.Null(Updates.ForUsers(update, [("fixed.test", "7.4.30"), ("new.test", "8.5")]));
        Assert.Equal("", Updates.ForUsers(update, [("new.test", "8.5")])?.Users);
    }

    [Fact]
    public async Task Another_php_version_does_not_change_sites_without_their_own()
    {
        var operations = new Operations(_home);
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(_home.Root, "recipes")).FullName, "php.yml"), "id: php\nname: PHP\ndetect:\n  file: version.txt\n  pattern: 'v(\\d+\\.\\d+\\.\\d+)'\n");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(_home.Certs).FullName, "cacert.pem"), "");
        foreach (var version in new[] { "7.4.33", "8.6.0" })
        {
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(_directory, version)).FullName, "version.txt"), "v" + version);
            await operations.ImportAsync(_home.LoadRecipes()["php"], Path.Combine(_directory, version));
        }

        Assert.Equal("7.4", _home.LoadSettings().Php);
    }

    [Theory]
    [InlineData(Removal.Nothing, true, true)]
    [InlineData(Removal.Components, false, true)]
    [InlineData(Removal.Everything, false, false)]
    public void Uninstalling_removes_what_was_chosen_and_never_projects(Removal removal, bool components, bool databases)
    {
        string Write(params string[] parts)
        {
            var file = Path.Combine([_home.Root, .. parts]);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "x");
            return file;
        }

        var runtime = Write("runtimes", "php", "8.5.0", "php.exe");
        File.SetAttributes(runtime, FileAttributes.ReadOnly);
        var database = Write("data", "mariadb", "ibdata1");
        var copy = Write("backups", "mariadb", "shop.sql");
        var catalogue = Write("www", "blog", "index.php");
        var project = Write("data", "own", "index.php");
        _home.CreateSite(new SiteConfig { Domain = "own.test", Path = Path.GetDirectoryName(project)! });

        // A link to a project must be removed without touching the project.
        var outside = Directory.CreateDirectory(Path.Combine(_directory, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "index.php"), "x");
        using (var link = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(_home.Runtimes, "link")}\" \"{outside}\"") { CreateNoWindow = true })!)
        {
            link.WaitForExit();
        }

        Assert.Empty(Uninstaller.Remove(_home, removal));
        Assert.Equal((components, databases, databases), (File.Exists(runtime), File.Exists(database), File.Exists(copy)));
        Assert.Equal(components, Directory.Exists(Path.Combine(_home.Runtimes, "link")));
        Assert.True(File.Exists(catalogue) && File.Exists(project) && File.Exists(Path.Combine(outside, "index.php")));
        if (components)
        {
            File.SetAttributes(runtime, FileAttributes.Normal);
            Directory.Delete(Path.Combine(_home.Runtimes, "link"));
        }
    }

    [Fact]
    public void Composer_versions_are_read_for_both_lines()
    {
        var versions = Composer.ParseVersions("""{"stable":[{"version":"2.11.4"},{"version":"2.2.34"},{"version":"1.10.27"}],"preview":[{"version":"3.0.0-RC1"}]}""");
        Assert.Equal(("2.11.4", "2.2.34"), (versions["stable"], versions["2.2"]));
        Assert.True(Composer.IsPackage("monolog/monolog:^3.0"));
        Assert.False(Composer.IsPackage("--working-dir=C:/"));
    }

    [Theory]
    [InlineData("v20.11.1", "20.11.1")]
    [InlineData("22", "22")]
    [InlineData("lts/iron", "20")]
    [InlineData("lts/*", "")]
    [InlineData("^20.1.0", "20")]
    [InlineData("~20.3.1", "20.3")]
    [InlineData("20.x", "20")]
    [InlineData(">=18", "")]
    [InlineData("18 || 20", "")]
    public void Node_version_of_a_project_is_understood(string text, string expected) => Assert.Equal(expected, NodeVersions.Normalize(text));

    [Fact]
    public void Node_version_follows_the_site_then_the_project_then_the_default()
    {
        foreach (var version in new[] { "18.20.8", "20.20.2", "24.24.0" })
        {
            var store = Directory.CreateDirectory(Path.Combine(_home.Runtimes, "node", version)).FullName;
            File.WriteAllText(Path.Combine(store, "vhostel-runtime.yml"), $"id: node\nversion: \"{version}\"\n");
        }

        var project = Directory.CreateDirectory(Path.Combine(_directory, "project")).FullName;
        ToolChoice Choose(string own, string standard) =>
            NodeVersions.Choose(new Settings { Node = standard }, new RuntimeStore(_home), new SiteConfig { Domain = "a.test", Path = project, Node = own });

        Assert.Null(Choose("", "").Runtime);
        Assert.Equal("24.24.0", Choose("", "24").Runtime?.Version);
        File.WriteAllText(Path.Combine(project, "package.json"), """{"engines":{"node":"^18"}}""");
        Assert.Equal("18.20.8", Choose("", "24").Runtime?.Version);
        File.WriteAllText(Path.Combine(project, ".nvmrc"), "v20\n");
        Assert.Equal("20.20.2", Choose("", "24").Runtime?.Version);
        Assert.Equal("24.24.0", Choose("24", "").Runtime?.Version);
        Assert.Null(Choose("system", "24").Runtime);
        File.WriteAllText(Path.Combine(project, ".nvmrc"), "16.1.0\n");
        Assert.Equal(("24.24.0", "16.1.0"), (Choose("", "24").Runtime!.Version, Choose("", "24").Missing));
    }

    [Fact]
    public void Node_lines_contain_stable_releases_for_windows()
    {
        var lines = NodeVersions.ParseLines("""
            [{"version":"v27.0.0-alpha.1","files":["win-x64-zip"],"lts":false},{"version":"v26.15.0","files":["win-x64-zip"],"lts":"Lithium"},
             {"version":"v26.14.0","files":["win-x64-zip"],"lts":false},{"version":"v25.9.0","files":["linux-x64"],"lts":false},{"version":"v8.1.0","files":["win-x64-zip"],"lts":false}]
            """);
        Assert.Equal([new NodeLine("26", "26.15.0", true)], lines);
    }

    [Theory]
    [InlineData("https://shop.test/pl/", "http://127.77.1.2/pl/")]
    [InlineData("/login?next=1", "http://127.77.1.2/login?next=1")]
    [InlineData("https://accounts.example.com/", null)]
    public void Redirects_are_followed_within_the_site_only(string location, string? expected) =>
        Assert.Equal(expected, Upgrades.Next(new Uri("http://127.77.1.2/"), "shop.test", new Uri(location, UriKind.RelativeOrAbsolute))?.AbsoluteUri);

    [Fact]
    public void A_service_without_a_version_needs_the_line_of_its_data()
    {
        var recipe = _home.LoadRecipes()["mariadb"];
        var service = new ServiceConfig { Name = "mariadb", Component = "mariadb" };
        Assert.Equal("", DataFiles.Specification(_home, recipe, service));
        Directory.CreateDirectory(Path.Combine(_home.Data, "mariadb"));
        DataFiles.Record(_home, "mariadb", "10.11.9");
        Assert.Equal("10.11", DataFiles.Specification(_home, recipe, service));
    }

    [Fact]
    public void Program_update_needs_a_digest_and_respects_intermediate_versions()
    {
        static string Release(string version, string body, string digest) => $$"""
            {"tag_name":"v{{version}}","prerelease":false,"body":"{{body}}","assets":[{"name":"Vhostel-{{version}}-x64-setup.exe","browser_download_url":"https://github.com/a/{{version}}.exe"{{digest}}}]}
            """;
        const string digest = ",\"digest\":\"sha256:abc\"";
        var json = $"[{Release("2.0.0", @"Big\nRequires: 1.5.0\n", digest)},{Release("1.6.0", "", "")},{Release("1.5.0", "Notes", digest)}]";

        Assert.Equal("1.5.0", Updates.ParseProgram(json, "1.0.0")?.Version);
        Assert.Equal("2.0.0", Updates.ParseProgram(json, "1.5.0")?.Version);
        Assert.Null(Updates.ParseProgram(json, "2.0.0"));
    }

    [Fact]
    public void Upgrades_visit_every_line_only_where_it_is_required()
    {
        var php = Upgrades.Paths(_home.LoadRecipes()["php"], "7.4.33", ["8.1.2", "8.0.1", "8.0.30", "7.4.33", "7.3.1"], true);
        Assert.Equal(["8.0", "8.1"], php.Select(path => path.Line));
        Assert.Equal(["8.0", "8.1"], php[1].Steps);

        var postgres = Upgrades.Paths(_home.LoadRecipes()["postgresql"], "16.4", ["18.1", "17.6", "16.9"], false);
        Assert.Equal(["17", "18"], postgres.Select(path => path.Line));
        Assert.Equal(["18"], postgres[1].Steps);
    }

    [Fact]
    public void Broken_pages_stop_an_upgrade()
    {
        Assert.Null(Upgrades.Judge(HttpStatusCode.OK, "<p>Fatal error: how to fix it</p>"));
        Assert.Null(Upgrades.Judge(HttpStatusCode.Found, ""));
        Assert.Equal("HTTP 500", Upgrades.Judge(HttpStatusCode.InternalServerError, ""));
        Assert.StartsWith("Uncaught Error", Upgrades.Judge(HttpStatusCode.OK, "<br />\n<b>Fatal error</b>:  Uncaught Error: Call to undefined function each()"));

        Upgrades.Compare([new DatabaseInfo("shop", 10, 4)], [new DatabaseInfo("shop", 99, 4)]);
        Assert.Throws<VhostelException>(() => Upgrades.Compare([new DatabaseInfo("shop", 10, 4)], [new DatabaseInfo("shop", 10, 3)]));
        Assert.Throws<VhostelException>(() => Upgrades.Compare([new DatabaseInfo("shop", 10, 4)], []));
    }

    [Fact]
    public void Debugger_matches_the_line_and_the_thread_model()
    {
        static string Link(string file, char digit) => $"<a title=\"SHA256:&nbsp;{new string(digit, 64)}\" href='/files/{file}'>x</a>\n";
        var html = Link("php_xdebug-3.5.3-8.5-ts-vs17-x86_64.dll", '1') + Link("php_xdebug-3.5.3-8.5-nts-vs17-x86_64.dll", '2') + Link("php_xdebug-3.4.0-8.4-nts-vs17-x86_64.dll", '3')
            + Link("php_xdebug-3.6.0alpha1-8.5-nts-vs17-x86_64.dll", '4') + Link("php_xdebug-2.9.8-7.1-vc14-nts-x86_64.dll", '5');

        var offer = Xdebug.Select(html, "8.5")!;
        Assert.Equal(("3.5.3", new string('2', 64)), (offer.Version, offer.Sha256));
        Assert.Equal("2.9.8", Xdebug.Select(html, "7.1")?.Version);
        Assert.Null(Xdebug.Select(html, "8.6"));
    }

    [Fact]
    public void Debugger_is_loaded_only_for_its_site()
    {
        var php = new Runtime("php", "8.5.0", _directory, "", _directory);
        string Ini(bool enabled) => PhpIni.Build(_home, php, new Settings(), new SiteConfig { Domain = "a.test", Path = _directory, Xdebug = enabled });

        Assert.Throws<VhostelException>(() => Ini(true));
        var library = Path.Combine(Directory.CreateDirectory(Path.Combine(_home.Root, "tools", "xdebug", "8.5")).FullName, "php_xdebug-3.5.3-8.5-nts-vs17-x86_64.dll");
        File.WriteAllText(library, "");
        Assert.Contains($"zend_extension = \"{library}\"", Ini(true));
        Assert.DoesNotContain("xdebug", Ini(false));
    }

    [Fact]
    public void Catalogue_entries_are_complete_and_refer_to_existing_profiles()
    {
        var profiles = _home.LoadProfiles();
        var apps = _home.LoadApps();
        Assert.True(apps.Count > 35);
        foreach (var app in apps.Values)
        {
            Assert.True(app.Name != "" && app.Description != "" && app.Php != "" && app.Homepage.StartsWith("https://", StringComparison.Ordinal), app.Id);
            Assert.True(app.Package != "" ^ app.Sources.Count > 0, app.Id);
            Assert.True(app.Profile == "" || profiles.ContainsKey(app.Profile), app.Id);
        }
    }

    [Fact]
    public void Application_receives_escaped_connection_details()
    {
        var project = Directory.CreateDirectory(Path.Combine(_directory, "blog")).FullName;
        File.WriteAllText(Path.Combine(project, "wp-config-sample.php"), "'database_name_here' 'username_here' 'password_here' 'localhost' 'put your unique phrase here' 'put your unique phrase here'");

        Assert.True(AppCatalog.Configure(AppCatalog.Find(_home, "wordpress"), project, Server, "blog"));
        var parts = File.ReadAllText(Path.Combine(project, "wp-config.php")).Split(' ');
        Assert.Equal(["'blog'", "'root'", @"'pa\'ss\\word'", "'127.77.0.1:3307'"], parts[..4]);
        Assert.NotEqual(parts[4], parts[5]);
    }

    [Fact]
    public void Environment_variable_is_replaced_also_when_commented_out()
    {
        Assert.Equal("A=1\nDB_HOST=127.77.0.1\n", AppCatalog.SetVariable("A=1\n# DB_HOST=x\n", "DB_HOST", "127.77.0.1"));
        Assert.Equal("A=1\nB=\"a b\\$c\"\n", AppCatalog.SetVariable("A=1\n", "B", "a b$c"));
    }

    [Fact]
    public void Archive_content_is_found_below_its_only_directory()
    {
        var single = Directory.CreateDirectory(Path.Combine(_directory, "single", "wordpress")).FullName;
        Assert.Equal(single, AppCatalog.ContentOf(Path.GetDirectoryName(single)!, new AppRecipe()));
        var upload = Directory.CreateDirectory(Path.Combine(_directory, "nested", "opencart-4", "upload")).FullName;
        Assert.Equal(upload, AppCatalog.ContentOf(Path.Combine(_directory, "nested"), new AppRecipe { Root = "upload" }));
        Assert.Throws<VhostelException>(() => AppCatalog.ContentOf(Path.Combine(_directory, "single"), new AppRecipe { Root = "upload" }));
    }

    [Fact]
    public void Copies_are_listed_from_the_newest_and_stay_in_their_directory()
    {
        var folder = Directory.CreateDirectory(Backups.Folder(_home, "mysql", "shop")).FullName;
        foreach (var name in new[] { "20260101-100000-000.sql.gz", "20260102-100000-000-auto.sql.gz" })
        {
            using var stream = new GZipStream(File.Create(Path.Combine(folder, name)), CompressionLevel.Fastest);
            stream.Write("SELECT 1;"u8);
        }

        Assert.Equal([true, false], Backups.List(_home, "mysql", "shop").Select(backup => backup.Automatic));
        Assert.Throws<VhostelException>(() => Backups.Remove(_home, "mysql", "shop", @"..\..\..\vhostel.yml"));
        Assert.Throws<VhostelException>(() => Backups.Folder(_home, "mysql", @"..\other"));
        Backups.Remove(_home, "mysql", "shop", "20260101-100000-000.sql.gz");
        Assert.Single(Backups.List(_home, "mysql", "shop"));
    }

    [Fact]
    public void Broad_directories_are_never_excluded_from_scanning()
    {
        Assert.False(Defender.IsProject(@"C:\"));
        Assert.False(Defender.IsProject(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.True(Defender.IsProject(@"D:\www\shop"));
        Assert.Equal("'it''s'", Elevation.Literal("it's"));
    }
}
