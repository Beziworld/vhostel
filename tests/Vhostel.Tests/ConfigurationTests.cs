using Vhostel.Core;

namespace Vhostel.Tests;

public sealed class ConfigurationTests : IDisposable
{
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, "home-" + Guid.NewGuid().ToString("N"));
    private readonly Home _home;

    public ConfigurationTests() => _home = new Home(_root);

    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData("8.5.13", "8.5", true)]
    [InlineData("8.5.13", "8.5.13", true)]
    [InlineData("8.5.13", "", true)]
    [InlineData("8.15.1", "8.1", false)]
    [InlineData("8.5.13", "8.5.1", false)]
    public void Matches_release_line_by_whole_segments(string version, string specification, bool expected) =>
        Assert.Equal(expected, RuntimeStore.Matches(version, specification));

    [Fact]
    public void Resolve_picks_the_numerically_newest_version()
    {
        AddPhp("8.4.9");
        AddPhp("8.4.28");
        AddPhp("7.4.33");

        Assert.Equal("8.4.28", new RuntimeStore(_home).Resolve("php", "8.4").Version);
        Assert.Throws<VhostelException>(() => new RuntimeStore(_home).Resolve("php", "8.5"));
    }

    [Theory]
    [InlineData("5.6.40", true)]
    [InlineData("8.6.0", true)]
    [InlineData("5.5.38", false)]
    [InlineData("8.7.0", false)]
    public void Php_recipe_supports_the_declared_range(string version, bool expected) =>
        Assert.Equal(expected, RuntimeStore.IsSupported(_home.LoadRecipes()["php"], version));

    [Fact]
    public void Offers_prefer_the_source_with_a_checksum()
    {
        var recipe = _home.LoadRecipes()["php"];
        const string json = """{"8.5":{"version":"8.5.13","nts-vs17-x64":{"zip":{"path":"a.zip","sha256":"abc"}},"ts-vs17-x64":{"zip":{"path":"b.zip","sha256":"def"}}}}""";
        const string html = """<a href="php-8.5.13-nts-Win32-vs17-x64.zip"></a><a href="php-5.6.40-nts-Win32-VC11-x64.zip"></a><a href="php-5.5.38-nts-Win32-VC11-x64.zip"></a>""";

        var offers = RuntimeStore.Merge(recipe,
            RuntimeStore.ParsePhpReleases(json, new Uri(recipe.Sources[0].Url), recipe.Sources[0].Variant)
                .Concat(RuntimeStore.ParseHtmlIndex(html, recipe.Sources[1])));

        Assert.Equal(["8.5.13", "5.6.40"], offers.Select(offer => offer.Version));
        Assert.Equal("abc", offers[0].Sha256);
        Assert.Equal("https://downloads.php.net/~windows/releases/archives/php-5.6.40-nts-Win32-VC11-x64.zip", offers[1].Url.ToString());
    }

    [Fact]
    public void Recipe_from_user_directory_replaces_the_bundled_one_and_loses_trust()
    {
        Directory.CreateDirectory(Path.Combine(_root, "recipes"));
        File.WriteAllText(Path.Combine(_root, "recipes", "php.yml"), "id: php\ndetect: {file: a.exe, pattern: '(.*)'}\n");

        Assert.True(_home.LoadRecipes()["nginx"].BuiltIn);
        Assert.False(_home.LoadRecipes()["php"].BuiltIn);
    }

    [Fact]
    public void Ini_layers_are_ordered_from_general_to_specific()
    {
        var php = AddPhp("8.5.13", "php_curl.dll", "php_xdebug.dll");
        File.WriteAllText(Path.Combine(_home.PhpConfig, "php.ini"), "memory_limit = 1M");
        File.WriteAllText(Path.Combine(_home.PhpConfig, "8.5.ini"), "memory_limit = 2M");
        File.WriteAllText(Path.Combine(_home.PhpConfig, "8.4.ini"), "memory_limit = 9M");
        var site = new SiteConfig { Domain = "a.test", Path = _root, Ini = "memory_limit = 3M", Extensions = ["xdebug"] };

        var ini = PhpIni.Build(_home, php, new Settings(), site);

        var limits = ini.Split('\n').Where(line => line.StartsWith("memory_limit", StringComparison.Ordinal)).Select(line => line.Trim());
        Assert.Equal(["memory_limit = 512M", "memory_limit = 1M", "memory_limit = 2M", "memory_limit = 3M"], limits);
        Assert.Contains("extension = php_curl.dll", ini);
        Assert.Contains("zend_extension = \"" + Path.Combine(php.Directory, "ext", "php_xdebug.dll"), ini);
    }

    [Fact]
    public void Site_can_disable_a_default_extension() =>
        Assert.DoesNotContain("gd", PhpIni.SelectExtensions([], ["-gd"]));

    [Fact]
    public void Sites_share_a_pool_only_when_their_configuration_is_identical()
    {
        AddPhp("8.5.13");
        Pool Build(string domain, string ini, bool isolate = false) =>
            Plan.BuildPool(_home, new Settings(), new RuntimeStore(_home), new SiteConfig { Domain = domain, Path = _root, Ini = ini, Isolate = isolate });

        Assert.Equal(Build("a.test", "").Key, Build("b.test", "").Key);
        Assert.NotEqual(Build("a.test", "", true).Key, Build("b.test", "", true).Key);
        Assert.NotEqual(Build("a.test", "").Key, Build("a.test", "memory_limit = 1G").Key);
    }

    [Fact]
    public void Old_php_uses_one_port_per_worker()
    {
        AddPhp("5.6.40");
        AddPhp("7.1.33");
        Pool Build(string version) =>
            Plan.BuildPool(_home, new Settings(), new RuntimeStore(_home), new SiteConfig { Domain = "a.test", Path = _root, Php = version });

        Assert.Equal(4, Build("5.6").PortCount);
        Assert.Equal(1, Build("7.1").PortCount);
    }

    [Fact]
    public void Created_site_survives_a_round_trip_and_keeps_comments_when_php_changes()
    {
        _home.CreateSite(new SiteConfig { Domain = "a.test", Path = _root, Php = "8.5" });
        var file = _home.SiteFile("a.test");

        File.WriteAllText(file, Home.SetScalar(File.ReadAllText(file), "php", "7.4"));

        var site = Assert.Single(_home.LoadSites());
        Assert.Equal("7.4", site.Php);
        Assert.True(site.Https);
        Assert.Contains("# processes:", File.ReadAllText(file));
    }

    [Theory]
    [InlineData("a.test; include x")]
    [InlineData("a.test\n1.2.3.4 bank.pl")]
    [InlineData("a.test\n")]
    [InlineData("bez-kropki")]
    [InlineData("../a.test")]
    public void Unsafe_domains_are_rejected(string domain) =>
        Assert.Throws<VhostelException>(() => Validation.Domain(domain));

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("192.168.1.10")]
    [InlineData("127.1")]
    public void Only_loopback_addresses_are_accepted(string address) =>
        Assert.Throws<VhostelException>(() => Validation.Settings(new Settings { Address = address }));

    [Fact]
    public void Misspelled_setting_is_reported_with_its_location()
    {
        File.WriteAllText(Path.Combine(_home.Sites, "a.yml"), "domain: a.test\npatth: C:\\x\n");
        Assert.Contains("wiersz 2", Assert.Throws<VhostelException>(() => _home.LoadSites()).Message);
    }

    [Fact]
    public void Template_values_are_not_expanded_again() =>
        Assert.Equal("{{b}}", NginxConfig.Render("{{a}}", new() { ["a"] = "{{b}}", ["b"] = "x" }));

    [Fact]
    public void Profiles_are_detected_by_files()
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "wp", "wp-includes"));
        File.WriteAllText(Path.Combine(project.FullName, "version.php"), "");

        Assert.Equal("wordpress", Plan.DetectProfile(_home.LoadProfiles().Values, project.Parent!.FullName).Id);
        Assert.Equal("php", Plan.DetectProfile(_home.LoadProfiles().Values, _root).Id);
    }

    [Fact]
    public void Hosts_block_is_replaced_and_foreign_lines_stay()
    {
        var first = HostsFile.Render("127.0.0.1 localhost\r\n# own note\r\n", "127.77.0.1", ["b.test", "a.test"]);
        var second = HostsFile.Render(first, "127.77.0.1", ["c.test"]);

        Assert.Equal("127.0.0.1 localhost\r\n# own note\r\n# BEGIN Vhostel\r\n127.77.0.1 c.test\r\n# END Vhostel\r\n", second);
        Assert.Equal("127.0.0.1 localhost\r\n# own note\r\n", HostsFile.Render(second, "127.77.0.1", []));
        Assert.Equal(["x.test"], HostsFile.Missing(second, "127.77.0.1", ["c.test", "x.test"]));
    }

    [Fact]
    public void Certificate_is_reused_until_names_change()
    {
        var certificates = new Certificates(_home);
        var before = File.ReadAllText(certificates.Ensure(["a.test"]).Certificate);

        Assert.Equal(before, File.ReadAllText(certificates.Ensure(["a.test"]).Certificate));
        Assert.NotEqual(before, File.ReadAllText(certificates.Ensure(["a.test", "www.a.test"]).Certificate));
    }

    private Runtime AddPhp(string version, params string[] extensions)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_home.Runtimes, "php", version)).FullName;
        var ext = Directory.CreateDirectory(Path.Combine(directory, "ext")).FullName;
        File.WriteAllText(Path.Combine(directory, "vhostel-runtime.yml"), $"id: php\nversion: \"{version}\"\n");
        foreach (var extension in extensions)
        {
            File.WriteAllText(Path.Combine(ext, extension), "");
        }

        return new Runtime("php", version, directory, "", directory);
    }
}
