using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Vhostel.Core;

/** <summary>Immutable description of a process; Arguments is passed to Windows verbatim.</summary> */
public sealed record ProcessSpec(string Name, string File, string Arguments, string Directory, IReadOnlyDictionary<string, string> Env, RestartPolicy Restart)
{
    /** <summary>Asks the process to finish by Ctrl+C before it is terminated; requires a console program.</summary> */
    public bool Graceful { get; init; }

    /** <summary>Address that has to accept connections before the process counts as running.</summary> */
    public (string Address, int Port)? Ready { get; init; }

    /** <summary>Accepts a program that listens on all addresses instead of the one in Ready.</summary> */
    public bool ReadyOnAnyAddress { get; init; }

    /** <summary>When set, the process starts on the first connection to Ready and ends after this time without activity.</summary> */
    public TimeSpan? IdleAfter { get; init; }

    /** <summary>Work done before the first start; a returned text describes a failure.</summary> */
    public Func<string?>? Prepare { get; init; }
}

public enum ProcessState { Sleeping, Starting, Running, Waiting, Stopped, Failed }

/** <summary>Keeps a process running, restarts it with a growing delay and collects its output.</summary> */
public sealed class ManagedProcess : IAsyncDisposable
{
    private const int MaxFailures = 10;
    private const int MaxFailedWakeUps = 3;
    private static readonly TimeSpan GracefulTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StableAfter = TimeSpan.FromSeconds(30);

    private readonly ProcessSpec _spec;
    private readonly LogFile _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private volatile int _processId;
    private volatile ProcessState _state = ProcessState.Starting;
    private volatile int _restarts;
    private volatile string _error = "";

    public ManagedProcess(ProcessSpec spec, string logFile)
    {
        _spec = spec;
        _log = new LogFile(logFile);
        _loop = Task.Run(SuperviseAsync);
    }

    public string Name => _spec.Name;
    public ProcessState State => _state;
    public int ProcessId => _processId;
    public int Restarts => _restarts;

    /** <summary>Completes when the process has ended and will not be started again.</summary> */
    public Task Finished => _loop;

    /** <summary>Explains a failed state.</summary> */
    public string Error => _error;
    public bool IsAlive => _state is ProcessState.Sleeping or ProcessState.Starting or ProcessState.Running;

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _loop;
        _log.Dispose();
        _stop.Dispose();
    }

    public static TimeSpan Delay(int failures) => TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, failures - 1)));

    private async Task SuperviseAsync()
    {
        if (_spec.Prepare is { } prepare && await PrepareAsync(prepare) is { } problem)
        {
            Fail(problem);
            return;
        }

        if (_spec is { IdleAfter: { } idleAfter, Ready: { } ready })
        {
            await SuperviseOnDemandAsync(ready, idleAfter);
            return;
        }

        var failures = 0;
        while (true)
        {
            var watch = Stopwatch.StartNew();
            int exitCode;
            try
            {
                exitCode = await RunOnceAsync(_stop.Token);
            }
            catch (OperationCanceledException)
            {
                _state = ProcessState.Stopped;
                return;
            }
            catch (Exception exception) when (exception is Win32Exception or IOException)
            {
                Fail($"Nie można uruchomić {_spec.File}: {exception.Message}");
                return;
            }

            _log.Write("[vhostel] " + Tr($"Proces zakończył się kodem {exitCode}."));
            if (_spec.Restart == RestartPolicy.Never || (_spec.Restart == RestartPolicy.OnFailure && exitCode == 0))
            {
                _state = ProcessState.Stopped;
                return;
            }

            failures = watch.Elapsed > StableAfter ? 1 : failures + 1;
            if (failures >= MaxFailures)
            {
                Fail($"{MaxFailures} kolejnych nieudanych prób, ostatni kod wyjścia {exitCode}. Szczegóły są w dzienniku.");
                return;
            }

            _state = ProcessState.Waiting;
            _restarts++;
            try
            {
                await Task.Delay(Delay(failures), _stop.Token);
            }
            catch (OperationCanceledException)
            {
                _state = ProcessState.Stopped;
                return;
            }
        }
    }

    /**
     * <summary>
     * Occupies the port with a listener that costs next to nothing. The first connection releases the
     * port to the real process and is relayed to it; all later connections reach the process directly.
     * </summary>
     */
    private async Task SuperviseOnDemandAsync((string Address, int Port) endpoint, TimeSpan idleAfter)
    {
        var failures = 0;
        try
        {
            while (true)
            {
                _state = ProcessState.Sleeping;
                var clients = await WaitForClientsAsync(endpoint);
                _state = ProcessState.Starting;
                var ready = false;
                using var run = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                foreach (var client in clients)
                {
                    _ = RelayAsync(client, endpoint, run.Token);
                }

                try
                {
                    var exitCode = await RunOnceAsync(run.Token, process => _ = SleepWhenIdleAsync(process, endpoint, idleAfter, run));
                    ready = _state == ProcessState.Running;
                    _log.Write("[vhostel] " + Tr($"Proces zakończył się kodem {exitCode}."));
                    _restarts++;
                }
                catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
                {
                    ready = true;
                }
                finally
                {
                    await run.CancelAsync();
                }

                failures = ready ? 0 : failures + 1;
                if (failures >= MaxFailedWakeUps)
                {
                    Fail($"{MaxFailedWakeUps} kolejne nieudane próby uruchomienia. Szczegóły są w dzienniku.");
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            _state = ProcessState.Stopped;
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or SocketException)
        {
            Fail($"Nie można uruchomić {_spec.File}: {exception.Message}");
        }
    }

    private async Task<List<TcpClient>> WaitForClientsAsync((string Address, int Port) endpoint)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var listener = new TcpListener(IPAddress.Parse(endpoint.Address), endpoint.Port);
            try
            {
                listener.Start();
            }
            catch (SocketException) when (attempt < 50)
            {
                // Windows may need a moment to release the port of a process that has just ended.
                await Task.Delay(100, _stop.Token);
                continue;
            }

            List<TcpClient> clients = [await listener.AcceptTcpClientAsync(_stop.Token)];
            while (listener.Pending())
            {
                clients.Add(await listener.AcceptTcpClientAsync(_stop.Token));
            }

            return clients;
        }
    }

    private async Task RelayAsync(TcpClient client, (string Address, int Port) endpoint, CancellationToken token)
    {
        using var server = new TcpClient();
        using (client)
        {
            try
            {
                while (_state == ProcessState.Starting)
                {
                    await Task.Delay(10, token);
                }

                await server.ConnectAsync(endpoint.Address, endpoint.Port, token);
                var request = client.GetStream().CopyToAsync(server.GetStream(), token);
                await server.GetStream().CopyToAsync(client.GetStream(), token);
                _ = request.ContinueWith(task => task.Exception, TaskContinuationOptions.OnlyOnFaulted);
            }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException)
            {
                // Either side closed the connection, which the other one notices by the same means.
            }
        }
    }

    /** <summary>Ends the run once neither activity nor an open connection was seen for the given time.</summary> */
    private async Task SleepWhenIdleAsync(Process process, (string Address, int Port) endpoint, TimeSpan idleAfter, CancellationTokenSource run)
    {
        try
        {
            using var job = Native.TrackActivity(process);
            var interval = TimeSpan.FromSeconds(Math.Min(30, idleAfter.TotalSeconds / 4));
            var last = Native.Activity(job);
            var quiet = Stopwatch.StartNew();
            while (quiet.Elapsed < idleAfter)
            {
                await Task.Delay(interval, run.Token);
                var current = Native.Activity(job);
                if (current != last || _state == ProcessState.Starting || Ports.HasClients(endpoint.Address, endpoint.Port))
                {
                    last = current;
                    quiet.Restart();
                }
            }

            await run.CancelAsync();
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
            // The process ended earlier for another reason.
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            _log.Write("[vhostel] " + Tr($"Nie można mierzyć bezczynności, proces będzie działał cały czas: {exception.Message}"));
        }
    }

    private void Fail(Message reason) => Fail(reason.ToString());

    private void Fail(string reason)
    {
        _log.Write("[vhostel] " + reason);
        _error = reason;
        _state = ProcessState.Failed;
    }

    private static async Task<string?> PrepareAsync(Func<string?> prepare)
    {
        try
        {
            return await Task.Factory.StartNew(prepare, TaskCreationOptions.LongRunning);
        }
        catch (Exception exception) when (exception is VhostelException or Win32Exception or IOException)
        {
            return exception.Message;
        }
    }

    /** <summary>Reports the running state once the listener appears.</summary> */
    private async Task WatchReadyAsync((string Address, int Port) ready, int processId)
    {
        var watch = Stopwatch.StartNew();
        while (_processId == processId && !_stop.IsCancellationRequested)
        {
            if (_spec.ReadyOnAnyAddress ? Ports.IsReachable(ready.Address, ready.Port) : Ports.IsListening(ready.Address, ready.Port))
            {
                _state = ProcessState.Running;
                return;
            }

            await Task.Delay(watch.Elapsed < TimeSpan.FromSeconds(15) ? 100 : 2000);
        }
    }

    private async Task InterruptAsync(Process process, Task exited)
    {
        // Sending Ctrl+C detaches the sender from its console, hence the separate process.
        var helper = Path.Combine(AppContext.BaseDirectory, "vhostel.exe");
        try
        {
            using var signal = Process.Start(new ProcessStartInfo(helper, $"interrupt {process.Id}") { CreateNoWindow = true })!;
            await exited.WaitAsync(GracefulTimeout);
        }
        catch (Exception exception) when (exception is Win32Exception or TimeoutException)
        {
            _log.Write("[vhostel] " + Tr($"Proces nie zakończył się na żądanie: {exception.Message}"));
        }
    }

    /** <summary>
     * Copies output on a dedicated thread. Reads from Windows process pipes block, so a few
     * supervised processes would otherwise exhaust the shared thread pool.
     * </summary> */
    private void Pump(StreamReader reader)
    {
        var thread = new Thread(() =>
        {
            try
            {
                while (reader.ReadLine() is { } line)
                {
                    _log.Write(line);
                }
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                // The process was released while its output was being read.
            }
        }, 256 * 1024) { IsBackground = true, Name = "log " + _spec.Name };
        thread.Start();
    }

    private async Task<int> RunOnceAsync(CancellationToken token, Action<Process>? started = null)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(_spec.File, _spec.Arguments)
        {
            WorkingDirectory = _spec.Directory,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var (key, value) in _spec.Env)
        {
            start.Environment[key] = value;
        }

        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        // Waiting for the exit event alone avoids hanging on output pipes held open by grandchildren.
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        process.Exited += (_, _) => exited.TrySetResult();
        if (_spec.Graceful)
        {
            Native.InheritInterrupt();
        }

        process.Start();
        process.StandardInput.Close();
        Pump(process.StandardOutput);
        Pump(process.StandardError);
        _processId = process.Id;
        started?.Invoke(process);
        if (_spec.Ready is { } ready)
        {
            _state = ProcessState.Starting;
            _ = WatchReadyAsync(ready, process.Id);
        }
        else
        {
            _state = ProcessState.Running;
        }

        try
        {
            await exited.Task.WaitAsync(token);
            return process.ExitCode;
        }
        finally
        {
            if (_spec.Graceful && !process.HasExited)
            {
                await InterruptAsync(process, exited.Task);
            }

            if (!process.HasExited)
            {
                process.Kill(true);
                process.WaitForExit(5000);
            }

            _processId = 0;
        }
    }
}

/** <summary>Append-only log with a single rotated predecessor.</summary> */
public sealed class LogFile(string path) : IDisposable
{
    public const long MaxBytes = 10 * 1024 * 1024;
    private readonly Lock _lock = new();
    private StreamWriter? _writer;
    private bool _disposed;

    public void Write(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                Append(line);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A full disk or a locked file costs a line; a reader that gave up would block the process instead.
            }
        }
    }

    /** <summary>Reads a log that another process may be writing.</summary> */
    public static List<string> Read(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        return lines;
    }

    private void Append(string line)
    {
        if (_writer is { BaseStream.Length: > MaxBytes })
        {
            _writer.Dispose();
            _writer = null;
            try
            {
                File.Move(path, path + ".1", true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Another program reads the file, so it keeps growing until the next attempt.
            }
        }

        if (_writer is not null && _writer.BaseStream.Position > _writer.BaseStream.Length)
        {
            // The file has been cleared; writing at the old position would fill the gap with zeros.
            _writer.Dispose();
            _writer = null;
        }

        _writer ??= new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
        _writer.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}");
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _writer?.Dispose();
        }
    }
}
