using System.ComponentModel;
using System.Diagnostics;

namespace Vhostel.Core;

/** <summary>Performs the few changes that Windows reserves for administrators, each after its own consent prompt.</summary> */
public static class Elevation
{
    /** <summary>Runs a command of the command line tool as administrator and waits for its result.</summary> */
    public static void Run(Home home, string commandLineTool, string command, Message failure)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(commandLineTool, $"--home \"{home.Root}\" {command}")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            })!;
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new VhostelException(failure);
            }
        }
        catch (Win32Exception exception)
        {
            throw new VhostelException("Nie udzielono zgody administratora, ustawienia Windows pozostały bez zmian.", exception);
        }
    }

    /** <summary>Runs a script in Windows PowerShell; used for settings that have no other supported interface.</summary> */
    public static string PowerShell(string script)
    {
        var program = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes("$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\n" + script));
        var (code, output) = RuntimeStore.Execute(program, $"-NoProfile -NonInteractive -OutputFormat Text -EncodedCommand {encoded}", Environment.SystemDirectory, 120);
        if (code != 0)
        {
            throw new VhostelException($"Windows odrzucił zmianę: {output}");
        }

        return output;
    }

    /** <summary>Text as a PowerShell literal in single quotes.</summary> */
    public static string Literal(string text) => $"'{text.Replace("'", "''")}'";
}
