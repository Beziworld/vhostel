using Vhostel.Core;

namespace Vhostel.Tests;

public sealed class ProxyTests : IDisposable
{
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, "home-" + Guid.NewGuid().ToString("N"));
    private readonly Home _home;
    private readonly Operations _operations;

    public ProxyTests() => _operations = new Operations(_home = new Home(_root));

    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData("3000", "http://127.0.0.1:3000")]
    [InlineData(" localhost:8080/ ", "http://localhost:8080")]
    [InlineData("https://[::1]:8443", "https://[::1]:8443")]
    [InlineData("https://example.com", "https://example.com")]
    public void Target_is_completed(string text, string expected) => Assert.Equal(expected, ProxyTarget.Parse(text).ToString());

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("70000")]
    [InlineData("http://127.0.0.1:3000/app")]
    [InlineData("http://user:secret@127.0.0.1")]
    [InlineData("ftp://127.0.0.1")]
    [InlineData("127.0.0.1:80; return 200")]
    [InlineData("http://$host:80")]
    public void Faulty_target_is_refused(string text) => Assert.Throws<VhostelException>(() => ProxyTarget.Parse(text));

    [Fact]
    public void Site_forwards_traffic_without_php_and_directory()
    {
        _operations.AddProxy("shop.test", "3000");
        var plan = Plan.Build(_home);
        Assert.Empty(plan.Problems);
        Assert.Empty(plan.Pools);
        var nginx = NginxConfig.Site(_home, plan with { Server = new Runtime("nginx", "1.29.4", _root, "", _root) }, plan.Sites.Single(), new FrontPorts(80, 443), null);
        Assert.Contains("proxy_pass http://127.0.0.1:3000;", nginx);
        Assert.Contains("proxy_set_header Host $http_host;", nginx);
        Assert.DoesNotContain("{{", nginx);

        _operations.SetProxy("shop.test", "https://127.0.0.1:9443");
        Assert.Equal("https://127.0.0.1:9443", _home.LoadSites().Single().Proxy);
        Assert.Empty(_operations.ToolUsers(NodeVersions.Id));
        Assert.DoesNotContain("", Defender.Proposed(_home));
        Assert.Empty(SiteImport.Find(_home, []));
    }

    [Fact]
    public void Target_must_not_lead_back()
    {
        Assert.Throws<VhostelException>(() => _operations.AddProxy("shop.test", "https://shop.test:9000"));
        Assert.Throws<VhostelException>(() => _operations.AddProxy("shop.test", "http://127.77.0.1"));
        Assert.Empty(_home.LoadSites());
    }

    [Fact]
    public void Published_ports_of_containers_are_read()
    {
        const string output = """
            WARNING: something unrelated
            {"Names":"web","Image":"nginx:alpine","Ports":"0.0.0.0:8080->80/tcp, [::]:8080->80/tcp, 127.0.0.1:9443->443/tcp"}
            {"Names":"db","Image":"postgres:17","Ports":"5432/tcp"}
            {"Names":"many","Image":"app","Ports":"0.0.0.0:7000-7002->7000-7002/tcp, 0.0.0.0:53->53/udp"}
            """;
        var containers = Docker.Parse(output);
        Assert.Equal(["db", "many", "web"], containers.Select(container => container.Name));
        Assert.Empty(containers[0].Ports);
        Assert.Equal([7000, 7001, 7002], containers[1].Ports.Select(port => port.Port));
        Assert.Equal(["http://127.0.0.1:8080", "https://127.0.0.1:9443"], containers[2].Ports.Select(port => port.Target));
    }
}
