using System.Diagnostics;
using System.Text;

namespace Vhostel.Core;

/** <summary>Runs PHP scripts outside of a terminal and passes their output on.</summary> */
public static class PhpCommand
{
    /** <summary>Passes every line of the output to the log; a failure contains the last lines. Another program than PHP may be run in the same environment.</summary> */
    public static async Task RunAsync(Home home, Pool pool, string directory, IReadOnlyList<string> arguments, Action<string> log, TimeSpan limitTime, string? program = null)
    {
        const int remembered = 12;
        pool.WriteIni(home);
        var start = new ProcessStartInfo(program ?? Path.Combine(pool.Php.Directory, "php.exe"), arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var (key, value) in pool.ProcessEnvironment(home).Concat(Composer.Environment(home)).Append(new("COMPOSER_NO_INTERACTION", "1")))
        {
            start.Environment[key] = value;
        }

        var tail = new Queue<string>();
        void Receive(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            lock (tail)
            {
                tail.Enqueue(line.Trim());
                if (tail.Count > remembered)
                {
                    tail.Dequeue();
                }

                log(line.Trim());
            }
        }

        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, data) => Receive(data.Data);
        process.ErrorDataReceived += (_, data) => Receive(data.Data);
        process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var limit = new CancellationTokenSource(limitTime);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            throw new VhostelException($"Polecenie trwało dłużej niż {limitTime.TotalMinutes:0} minut i zostało przerwane.");
        }

        if (process.ExitCode != 0)
        {
            lock (tail)
            {
                throw new VhostelException($"Polecenie nie powiodło się:\n{string.Join('\n', tail)}");
            }
        }
    }
}
