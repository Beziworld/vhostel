using Vhostel.Core;

namespace Vhostel.Tests;

public sealed class OperationsTests : IDisposable
{
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, "ops-" + Guid.NewGuid().ToString("N"));
    private readonly Home _home;
    private readonly Operations _operations;

    public OperationsTests()
    {
        _home = new Home(_root);
        _operations = new Operations(_home);
        _home.CreateSite(new SiteConfig { Domain = "a.test", Path = _root });
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void Direct_addresses_are_unique_and_independent_of_other_sites()
    {
        var names = Enumerable.Range(0, 3000).Select(index => $"site{index}.test").ToList();
        var all = Plan.DirectAddresses(names, "127.77.0.1");

        Assert.Equal(names.Count, all.Values.Distinct().Count());
        Assert.Equal(Plan.DirectAddresses(["a.test"], "127.77.0.1")["a.test"], Plan.DirectAddresses(["b.test", "a.test"], "127.77.0.1")["a.test"]);
    }

    [Fact]
    public void Public_directory_is_found_and_can_be_changed()
    {
        Directory.CreateDirectory(Path.Combine(_root, "app", "web"));
        File.WriteAllText(Path.Combine(_root, "app", "web", "index.php"), "");
        Assert.Equal(["web"], Plan.PublicDirectories(Path.Combine(_root, "app")));

        Directory.CreateDirectory(Path.Combine(_root, "my public"));
        _operations.SetDocroot("a.test", "my public");
        Assert.Equal("my public", _home.LoadSites()[0].Docroot);
        _operations.SetDocroot("a.test", ".");
        Assert.Equal(".", _home.LoadSites()[0].Docroot);
        Assert.Throws<VhostelException>(() => _operations.SetDocroot("a.test", "missing"));
    }

    [Fact]
    public void Managed_hosts_entries_are_listed_without_foreign_lines()
    {
        var content = HostsFile.Render("127.0.0.1 other.test\r\n", "127.77.0.1", ["b.test", "a.test"]);

        Assert.Equal(["a.test", "b.test"], HostsFile.Managed(content));
        Assert.Empty(HostsFile.Managed("127.0.0.1 other.test\r\n"));
    }

    [Theory]
    [InlineData("https")]
    [InlineData("enabled")]
    public void Flag_can_be_switched_off_and_on(string key)
    {
        bool Read() => key == "https" ? _home.LoadSites()[0].Https : _home.LoadSites()[0].Enabled;

        _operations.SetFlag("a.test", key, false);
        Assert.False(Read());
        _operations.SetFlag("a.test", key, true);
        Assert.True(Read());
    }

    [Theory]
    [InlineData("domain: a.test\npatth: C:\\x")]
    [InlineData("domain: a.test\npath: relative")]
    [InlineData("domain: b.test\npath: C:\\x")]
    public void Invalid_site_text_is_rejected_and_the_file_stays_unchanged(string text)
    {
        var before = File.ReadAllText(_home.SiteFile("a.test"));

        Assert.Throws<VhostelException>(() => _operations.SaveSite("a.test", text));
        Assert.Equal(before, File.ReadAllText(_home.SiteFile("a.test")));
    }

    [Fact]
    public void Domain_cannot_be_added_twice() =>
        Assert.Throws<VhostelException>(() => _home.CreateSite(new SiteConfig { Domain = "b.test", Aliases = ["a.test"], Path = _root }));
}
