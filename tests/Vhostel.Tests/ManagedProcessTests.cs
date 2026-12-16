using System.Diagnostics;
using Vhostel.Core;

namespace Vhostel.Tests;

public sealed class ManagedProcessTests : IDisposable
{
    private readonly string _directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "proc-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_directory, true);

    [Fact]
    public async Task Failing_process_is_restarted()
    {
        await using var process = Start("exit 3", RestartPolicy.OnFailure);
        await Until(() => process.Restarts >= 2);
    }

    [Fact]
    public async Task Successful_process_is_not_restarted_on_failure_policy()
    {
        await using var process = Start("exit 0", RestartPolicy.OnFailure);
        await Until(() => process.State == ProcessState.Stopped);
        Assert.Equal(0, process.Restarts);
    }

    [Fact]
    public async Task Killed_process_returns_with_a_new_identifier()
    {
        await using var process = Start("ping -n 60 127.0.0.1", RestartPolicy.Always);
        await Until(() => process.ProcessId != 0);
        var first = process.ProcessId;
        Process.GetProcessById(first).Kill(true);
        await Until(() => process.ProcessId != 0 && process.ProcessId != first);
    }

    [Fact]
    public async Task Disposing_ends_the_process()
    {
        var process = Start("ping -n 60 127.0.0.1", RestartPolicy.Always);
        await Until(() => process.ProcessId != 0);
        var id = process.ProcessId;
        await process.DisposeAsync();
        Assert.Throws<ArgumentException>(() => Process.GetProcessById(id));
    }

    [Fact]
    public void Delay_grows_and_is_capped() =>
        Assert.Equal([1, 2, 4, 30], new[] { 1, 2, 3, 9 }.Select(n => ManagedProcess.Delay(n).TotalSeconds));

    [Fact]
    public void Locked_log_neither_throws_nor_loses_later_lines()
    {
        var path = Path.Combine(_directory, "locked.log");
        using var log = new LogFile(path);
        using (new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            log.Write("lost");
        }

        log.Write("kept");
        Assert.EndsWith("kept", Assert.Single(LogFile.Read(path)));
    }

    private ManagedProcess Start(string command, RestartPolicy restart) => new(
        new ProcessSpec("test", Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /s /c \"{command}\"", _directory, new Dictionary<string, string>(), restart),
        Path.Combine(_directory, "test.log"));

    private static async Task Until(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), "Condition was not met in time.");
            await Task.Delay(20);
        }
    }
}

public sealed class OnDemandTests
{
    private const string Address = "127.77.0.1";

    private const string Server = """
        $l=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Parse('127.77.0.1'),PORT);$l.Start();
        while($true){$c=$l.AcceptTcpClient();$s=$c.GetStream();$b=$s.ReadByte();$s.WriteByte($b+1);$c.Close()}
        """;

    [Fact]
    public async Task Process_starts_with_the_first_connection_and_ends_when_idle()
    {
        var port = Ports.Allocate(Address, 39400, new HashSet<int>());
        var log = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N") + ".log");
        var command = Server.Replace("PORT", port.ToString()).ReplaceLineEndings("");
        var spec = new ProcessSpec("demand", Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            $"-NoProfile -Command \"{command}\"", AppContext.BaseDirectory, new Dictionary<string, string>(), RestartPolicy.Always)
        {
            Ready = (Address, port),
            IdleAfter = TimeSpan.FromSeconds(3),
        };
        await using (var process = new ManagedProcess(spec, log))
        {
            await WaitAsync(() => Ports.IsListening(Address, port));
            Assert.Equal((ProcessState.Sleeping, 0), (process.State, process.ProcessId));

            Assert.Equal(8, await AskAsync(port, 7));
            Assert.Equal(ProcessState.Running, process.State);
            Assert.Equal(5, await AskAsync(port, 4));

            await WaitAsync(() => process is { State: ProcessState.Sleeping, ProcessId: 0 });
            await WaitAsync(() => Ports.IsListening(Address, port));
            Assert.Equal(3, await AskAsync(port, 2));
            Assert.Equal(0, process.Restarts);
        }

        File.Delete(log);
    }

    private static async Task<int> AskAsync(int port, byte value)
    {
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync(Address, port);
        client.GetStream().WriteByte(value);
        return client.GetStream().ReadByte();
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 300 && !condition(); attempt++)
        {
            await Task.Delay(100);
        }

        Assert.True(condition());
    }
}
