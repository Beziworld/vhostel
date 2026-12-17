using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vhostel.Core;

/** <summary>Port of a container reachable from Windows; Target is ready to be used as the address of a site.</summary> */
public sealed record ContainerPort(string Target, int Port, int Internal);

public sealed record Container(string Name, string Image, List<ContainerPort> Ports);

/** <summary>State is "missing" without Docker, "stopped" when it does not answer and "ready" otherwise.</summary> */
public sealed record DockerStatus(string State, List<Container> Containers);

/** <summary>Reads running containers through the Docker command line; nothing is ever changed in them.</summary> */
public static partial class Docker
{
    private const int MaxPorts = 20;

    public static DockerStatus Status(Home home)
    {
        if (Program() is not { } program)
        {
            return new DockerStatus("missing", []);
        }

        try
        {
            var (code, output) = RuntimeStore.Execute(program, "ps --format \"{{json .}}\"", home.Run, 15);
            return code == 0 ? new DockerStatus("ready", Parse(output)) : new DockerStatus("stopped", []);
        }
        catch (Exception exception) when (exception is VhostelException or Win32Exception)
        {
            return new DockerStatus("stopped", []);
        }
    }

    /** <summary>Reads one JSON object per line; other lines are warnings.</summary> */
    public static List<Container> Parse(string output)
    {
        var containers = new List<Container>();
        foreach (var line in output.Split('\n', StringSplitOptions.TrimEntries).Where(line => line.StartsWith('{')))
        {
            using var document = JsonDocument.Parse(line);
            string Text(string name) => document.RootElement.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
            containers.Add(new Container(Text("Names"), Text("Image"), Ports(Text("Ports"))));
        }

        return [.. containers.OrderBy(container => container.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static List<ContainerPort> Ports(string text)
    {
        var ports = new Dictionary<int, ContainerPort>();
        foreach (Match match in PublishedPort().Matches(text))
        {
            var host = match.Groups["host"].Value.Trim('[', ']') switch
            {
                "0.0.0.0" => AppServer.Address,
                "::" => "::1",
                var other => other,
            };
            var (first, inside) = (int.Parse(match.Groups["port"].Value), int.Parse(match.Groups["inside"].Value));
            var last = match.Groups["last"].Success ? int.Parse(match.Groups["last"].Value) : first;
            for (var offset = 0; offset <= last - first && ports.Count < MaxPorts; offset++)
            {
                var scheme = inside + offset is 443 or 8443 ? "https" : "http";
                // The same port is usually published for IPv4 and IPv6; the first one is enough.
                ports.TryAdd(first + offset, new ContainerPort(new ProxyTarget(scheme, host, first + offset).ToString(), first + offset, inside + offset));
            }
        }

        return [.. ports.Values.OrderBy(port => port.Port)];
    }

    /** <summary>Docker Desktop adds itself to PATH only for programs started after its installation.</summary> */
    private static string? Program() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(Path.IsPathFullyQualified)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Docker", "Docker", "resources", "bin"))
            .Select(directory => Path.Combine(directory, "docker.exe")).FirstOrDefault(File.Exists);

    [GeneratedRegex(@"(?<host>\[[0-9a-fA-F:]+\]|[0-9.]+|::):(?<port>\d+)(?:-(?<last>\d+))?->(?<inside>\d+)(?:-\d+)?/tcp")]
    private static partial Regex PublishedPort();
}
