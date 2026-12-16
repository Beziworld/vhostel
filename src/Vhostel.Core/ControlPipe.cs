using System.IO.Pipes;
using System.Security.Principal;
using System.Text;

namespace Vhostel.Core;

/** <summary>Local command channel restricted to the Windows account that started the supervisor.</summary> */
public static class ControlPipe
{
    /** <summary>Prefix of a response that describes a failure.</summary> */
    public const string Failure = "ERROR ";

    /** <summary>Prefix of a response to a command that succeeded only partially.</summary> */
    public const string Warning = "WARNING ";

    private const int Listeners = 4;

    private static string Name(Home home) => "vhostel-" + home.Key;

    public static async Task ServeAsync(Home home, Func<string, Task<string>> handle, CancellationToken cancel)
    {
        // Several listeners keep status queries responsive while a service is being stopped.
        await Task.WhenAll(Enumerable.Range(0, Listeners).Select(_ => ListenAsync(home, handle, cancel)));
    }

    private static async Task ListenAsync(Home home, Func<string, Task<string>> handle, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            await using var pipe = new NamedPipeServerStream(Name(home), PipeDirection.InOut, Listeners, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.WaitForConnectionAsync(cancel);
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                var command = await reader.ReadLineAsync(cancel).AsTask().WaitAsync(TimeSpan.FromSeconds(5), cancel);
                var response = await handle(command ?? "");
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(response), cancel);
                pipe.WaitForPipeDrain();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception) when (exception is IOException or TimeoutException)
            {
                // A client that disconnects or stays silent must not stop the supervisor.
            }
        }
    }

    /**
     * <summary>
     * Rejects a channel opened by another account. The built-in check is not used, because it compares
     * group ownership and therefore fails when an elevated client talks to a regular supervisor.
     * </summary>
     */
    private static void RequireOwnServer(NamedPipeClientStream pipe)
    {
        using var user = WindowsIdentity.GetCurrent();
        var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
        if (owner is null || (!owner.Equals(user.User) && !owner.Equals(user.Owner)))
        {
            throw new VhostelException("Kanał sterowania należy do innego konta Windows.");
        }
    }

    /** <summary>Sends a command and turns a failure into an exception; returns null when no supervisor is running.</summary> */
    public static async Task<string?> RequestAsync(Home home, string command)
    {
        var response = await SendAsync(home, command);
        return response is not null && response.StartsWith(Failure, StringComparison.Ordinal)
            ? throw new VhostelException(response[Failure.Length..])
            : response;
    }

    /** <summary>Sends a command; returns null when no supervisor is running.</summary> */
    public static async Task<string?> SendAsync(Home home, string command)
    {
        await using var pipe = new NamedPipeClientStream(".", Name(home), PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(300);
            RequireOwnServer(pipe);
        }
        catch (TimeoutException)
        {
            return null;
        }

        await pipe.WriteAsync(Encoding.UTF8.GetBytes(command + "\n"));
        using var reader = new StreamReader(pipe, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }
}
