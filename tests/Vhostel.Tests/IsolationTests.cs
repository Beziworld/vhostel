using System.Net;
using System.Net.Sockets;
using System.Text;
using Vhostel.Core;

namespace Vhostel.Tests;

public sealed class IsolationTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("vhostel-").FullName;
    private readonly Home _home;
    private readonly string _project;

    public IsolationTests()
    {
        _home = new Home(Path.Combine(_directory, "home"));
        _project = Directory.CreateDirectory(Path.Combine(_directory, "shop")).FullName;
        Directory.CreateDirectory(Path.Combine(_project, "public"));
    }

    public void Dispose() => Directory.Delete(_directory, true);

    private string Ini(string domain, bool isolate = true, params string[] allow) =>
        PhpIni.Build(_home, new Runtime("php", "8.5.0", _directory, "", _directory), new Settings(), new SiteConfig { Domain = domain, Path = _project, Isolate = isolate, Allow = [.. allow], Ini = "open_basedir = none" });

    [Fact]
    public void Site_reaches_only_its_own_directories()
    {
        var limit = Ini("shop.test").Split('\n').Last(line => line.StartsWith("open_basedir", StringComparison.Ordinal));
        Assert.Contains(_project.Replace('\\', '/') + "/;", limit);
        Assert.Contains("/sites/shop.test/sessions/", limit);
        Assert.DoesNotContain("none", limit);
    }

    [Fact]
    public void Sites_do_not_share_processes_or_sessions() => Assert.NotEqual(Ini("a.test"), Ini("b.test"));

    [Fact]
    public void Separation_can_be_extended_or_turned_off()
    {
        Assert.Contains(_directory.Replace('\\', '/') + "/", Ini("shop.test", true, _directory));
        Assert.DoesNotContain("; Layer: isolation", Ini("shop.test", false));
    }

    [Fact]
    public void Root_folder_outside_of_the_site_directory_is_rejected()
    {
        var site = new SiteConfig { Domain = "shop.test", Path = Path.Combine(_project, "public"), Docroot = "..", Profile = "php" };
        Assert.Throws<VhostelException>(() => Plan.BuildSite(_home, new Settings(), new RuntimeStore(_home), _home.LoadProfiles(), site));
    }

    [Fact]
    public void Moving_a_site_keeps_the_root_folder_only_when_it_exists()
    {
        var operations = new Operations(_home);
        _home.CreateSite(new SiteConfig { Domain = "shop.test", Path = _project, Docroot = "public", Profile = "php" });
        var copy = Directory.CreateDirectory(Path.Combine(_directory, "new shop")).FullName;
        Directory.CreateDirectory(Path.Combine(copy, "web"));
        File.WriteAllText(Path.Combine(copy, "web", "index.php"), "");

        operations.SetPath("shop.test", copy);

        var site = Assert.Single(_home.LoadSites());
        Assert.Equal((copy, "web"), (site.Path, site.Docroot));
    }

    [Fact]
    public void Another_instance_receives_its_own_name_and_port()
    {
        var recipe = _home.LoadRecipes()["redis"];
        Services.Save(_home, new ServiceConfig { Name = "redis", Component = "redis" });
        var suggestion = Services.Suggest(_home, recipe);
        Assert.Equal("redis-2", suggestion.Name);
        Assert.NotEqual(6379, suggestion.Port);
    }

    [Theory]
    [InlineData("a`b")]
    [InlineData("a\";DROP")]
    [InlineData("-x")]
    [InlineData("")]
    public async Task Unsafe_database_names_are_rejected(string name)
    {
        var server = new Endpoint("db", "mysql", "8.4.0", "mysql", "127.0.0.1", 1, 0, "");
        await Assert.ThrowsAsync<VhostelException>(() => Databases.CreateAsync(_home, server, name));
    }

    [Fact]
    public async Task Redis_databases_are_read_from_the_protocol()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var info = "# Keyspace\r\ndb0:keys=3,expires=0\r\ndb2:keys=41,expires=1\r\n";
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buffer = new byte[1024];
            await stream.ReadAtLeastAsync(buffer, 1);
            await stream.WriteAsync("+OK\r\n"u8.ToArray());
            await stream.ReadAtLeastAsync(buffer, 1);
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"${info.Length}\r\n{info}\r\n"));
        });

        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var found = await Databases.ListAsync(_home, new Endpoint("redis", "redis", "4.1.7", "redis", "127.0.0.1", port, 0, ""));
        await server;
        Assert.Equal([("0", 3L), ("2", 41L)], found.Select(item => (item.Name, item.Items)));
    }
}
