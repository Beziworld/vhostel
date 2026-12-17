using System.Diagnostics;
using System.Text.Json;

namespace Vhostel.Core;

/** <summary>Hosts the engine in the current process and starts it in the background on request.</summary> */
public static class Supervisor
{
    /** <summary>Runs until a stop command or Ctrl+C arrives and returns the process exit code.</summary> */
    public static async Task<int> ServeAsync(Home home, Action<string> log, string? only = null)
    {
        using var instance = new Mutex(true, "Local\\vhostel-" + home.Key, out var isFirst);
        if (!isFirst)
        {
            throw new VhostelException("Vhostel już działa. Użyj: vhostel status");
        }

        UseSettings(home);
        Native.BindChildrenToCurrentProcess();
        LogFiles.Rotate(home);
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };

        await using var engine = new Engine(home, log, only);
        try
        {
            await engine.ApplyAsync();
        }
        catch (VhostelException exception)
        {
            log(Tr($"Błąd: {exception.Message}"));
            if (!engine.HasServices)
            {
                return 1;
            }
        }

        log(Tr("Vhostel działa.") + "\n" + engine.Status());
        await ControlPipe.ServeAsync(home, async command =>
        {
            switch (command)
            {
                case var text when text.Split(' ', 3) is ["control", var action, var name]:
                    return await GuardAsync(() => engine.ControlAsync(action, name), log);
                case var text when text.Split(' ') is ["share", var domain]:
                    return await GuardAsync(() => engine.ShareAsync(domain), log);
                case "unshare":
                    return await GuardAsync(engine.StopSharingAsync, log);
                case "status":
                    return engine.Status();
                case "snapshot":
                    return JsonSerializer.Serialize(engine.Snapshot());
                case "start":
                    return await GuardAsync(engine.StartAllAsync, log);
                case "reload":
                    return await GuardAsync(() => ReloadAsync(engine), log);
                case "stop":
                    stop.CancelAfter(200);
                    return Tr("Vhostel kończy pracę.");
                default:
                    return ControlPipe.Failure + Tr("Nieznane polecenie.");
            }
        }, stop.Token);
        return 0;
    }

    /** <summary>Starts the command line tool in the background and waits until it answers.</summary> */
    public static async Task StartAsync(Home home, string commandLineTool, string? only = null)
    {
        if (await ControlPipe.RequestAsync(home, only is null ? "start" : $"control start {only}") is not null)
        {
            return;
        }

        var file = Path.Combine(home.Logs, "vhostel.log");
        var known = LogFile.Read(file).Count;

        // Shell execution prevents the background process from inheriting the console handles.
        using var process = Process.Start(new ProcessStartInfo(commandLineTool, $"--home \"{home.Root}\" run --background" + (only is null ? "" : $" --only {only}"))
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        })!;
        while (!process.HasExited)
        {
            if (await ControlPipe.SendAsync(home, "status") is not null)
            {
                return;
            }
        }

        var lines = LogFile.Read(file).Skip(known).TakeLast(6).ToArray();
        var reason = lines.Length > 0 ? string.Join('\n', lines) : Tr($"Program {commandLineTool} zakończył się kodem {process.ExitCode}.");
        throw new VhostelException($"Vhostel nie wystartował.\n{reason}");
    }

    /** <summary>Controls one service; starting it also starts the supervisor, without anything else.</summary> */
    public static async Task<string> ControlAsync(Home home, string commandLineTool, string action, string name)
    {
        if (await ControlPipe.RequestAsync(home, $"control {action} {name}") is { } response)
        {
            return response;
        }

        if (action == "stop")
        {
            return Tr($"{name} nie działa.");
        }

        if (name != Engine.Web)
        {
            _ = File.Exists(home.ServiceFile(name)) ? name : throw new VhostelException($"Nie ma usługi {name}.");
        }

        await StartAsync(home, commandLineTool, name);
        return Tr($"Uruchomiono: {name}.");
    }

    /** <summary>Cheap check that needs no answer from the supervisor.</summary> */
    public static bool IsRunning(Home home)
    {
        if (!Mutex.TryOpenExisting("Local\\vhostel-" + home.Key, out var instance))
        {
            return false;
        }

        instance.Dispose();
        return true;
    }

    /** <summary>Requests a stop and waits until all components are gone.</summary> */
    public static async Task StopAsync(Home home)
    {
        if (await ControlPipe.SendAsync(home, "stop") is null)
        {
            return;
        }

        for (var attempt = 0; attempt < 400 && Mutex.TryOpenExisting("Local\\vhostel-" + home.Key, out var instance); attempt++)
        {
            instance.Dispose();
            await Task.Delay(100);
        }
    }

    private static async Task<string> ReloadAsync(Engine engine)
    {
        var problems = await engine.ApplyAsync();
        return problems.Count == 0 ? Tr("Konfiguracja przeładowana.") : ControlPipe.Warning + Tr("Przeładowano, ale pominięto:") + "\n" + string.Join('\n', problems);
    }

    private static async Task<string> GuardAsync(Func<Task<string>> action, Action<string> log)
    {
        try
        {
            return await action();
        }
        catch (Exception exception)
        {
            log(Tr($"Błąd: {(exception is VhostelException ? exception.Message : exception.ToString())}"));
            return ControlPipe.Failure + exception.Message;
        }
    }
}
