using System.Text.RegularExpressions;

namespace Vhostel.Core;

/**
 * <summary>
 * Remembers which version of a server wrote its data directory. Files of one release line are not readable by another one,
 * or are converted without a way back, so a server never opens data of a different line.
 * </summary>
 */
public static partial class DataFiles
{
    private const string Marker = ".vhostel-version";

    /** <summary>Files in which servers note their own version, used for directories without the marker.</summary> */
    private static readonly string[] ServerNotes = ["PG_VERSION", "mariadb_upgrade_info", "mysql_upgrade_info", "mysql_upgrade_history"];

    /** <summary>Version that wrote the data of a service, or null when there is no data or its origin is unknown.</summary> */
    public static string? Version(Home home, string service) =>
        ServerNotes.Prepend(Marker).Select(name => Path.Combine(home.Data, service, name)).Where(File.Exists)
            .Select(file => NumberPattern().Matches(File.ReadAllText(file)).LastOrDefault()?.Value).FirstOrDefault(version => version is not null);

    public static void Record(Home home, string service, string version) => File.WriteAllText(Path.Combine(home.Data, service, Marker), version);

    /** <summary>Version that a service needs; without an explicit choice it is the line of its data.</summary> */
    public static string Specification(Home home, Recipe recipe, ServiceConfig service) =>
        service.Version == "" && recipe.Service?.PerLine == true && Version(home, service.Name) is { } written ? recipe.Line(written) : service.Version;

    /** <summary>Chooses the installed version for a service; without an explicit choice it stays in the line of its data.</summary> */
    public static Runtime Resolve(Home home, RuntimeStore store, Recipe recipe, ServiceConfig service)
    {
        if (recipe.Service?.PerLine != true || Version(home, service.Name) is not { } written)
        {
            return store.Resolve(service.Component, service.Version);
        }

        var line = recipe.Line(written);
        var runtime = store.Resolve(service.Component, Specification(home, recipe, service));
        if (recipe.Line(runtime.Version) == line)
        {
            return runtime;
        }

        throw recipe.Service.Scheme is "mysql" or "postgres"
            ? new VhostelException($"Dane pochodzą z wersji {written}, a wersja {runtime.Version} używa innego formatu plików. Aby przenieść dane, otwórz ustawienia usługi i wybierz „Przejdź na nowszą”. Aby zostać przy starej wersji, ustaw version: \"{line}\".")
            : new VhostelException($"Dane pochodzą z wersji {written}, a wersja {runtime.Version} używa innego formatu plików. Ustaw version: \"{line}\".");
    }

    [GeneratedRegex(@"\d+(\.\d+){1,2}|\A\d+")]
    private static partial Regex NumberPattern();
}
