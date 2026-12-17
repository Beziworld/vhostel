using System.Text;
using Vhostel.Cli;
using Vhostel.Core;

Console.OutputEncoding = new UTF8Encoding(false);
Native.SuppressErrorDialogs();
if (args is ["interrupt", var target] && int.TryParse(target, out var processId))
{
    // Internal helper: delivers Ctrl+C to a supervised server.
    return Native.Interrupt(processId) ? 0 : 1;
}

if (File.Exists(Uninstaller.Marker))
{
    return 0;
}

try
{
    return await new Commands().RunAsync(args);
}
catch (VhostelException exception)
{
    Console.Error.WriteLine(Tr($"Błąd: {exception.Message}"));
    return 1;
}
