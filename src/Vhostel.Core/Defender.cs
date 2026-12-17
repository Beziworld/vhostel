namespace Vhostel.Core;

/**
 * <summary>
 * Excludes directories of the environment from real-time scanning of Windows Defender, only at the request of the user.
 * Windows hides the list of exclusions from regular accounts, so the directories added by the program are remembered.
 * </summary>
 */
public static class Defender
{
    private static string ListFile(Home home) => Path.Combine(home.Root, "config", "defender.txt");

    public static List<string> Excluded(Home home) => File.Exists(ListFile(home)) ? [.. File.ReadAllLines(ListFile(home)).Where(line => line != "")] : [];

    /** <summary>Directories with many small files that are read all the time.</summary> */
    public static List<string> Proposed(Home home) =>
        [.. new[] { home.Runtimes, home.Data, home.Run, home.Generated }.Concat(home.LoadValidSites().Where(site => !site.UsesProxy).Select(site => site.Path).Where(IsProject)).Distinct(StringComparer.OrdinalIgnoreCase)];

    /** <summary>Identifies the set of directories that the user has seen and accepted.</summary> */
    public static string Fingerprint(IEnumerable<string> paths) => Home.Hash(string.Join('\n', paths));

    /**
     * <summary>
     * Excludes the proposed directories and drops exclusions that are no longer needed; requires administrator rights.
     * Exclusions that existed before are not recorded, so that they are never removed.
     * </summary>
     */
    public static void Apply(Home home, string accepted)
    {
        var wanted = Proposed(home);
        if (Fingerprint(wanted) != accepted)
        {
            throw new VhostelException("Lista katalogów zmieniła się w trakcie. Sprawdź ją i spróbuj ponownie.");
        }

        var old = Excluded(home).Except(wanted, StringComparer.OrdinalIgnoreCase).ToList();
        // Positions are reported instead of paths, because the output encoding does not cover every file name.
        var output = Elevation.PowerShell((old.Count > 0 ? $"Remove-MpPreference -ExclusionPath {Paths(old)}\n" : "") + $$"""
            $known = @((Get-MpPreference).ExclusionPath)
            $wanted = {{Paths(wanted)}}
            for ($i = 0; $i -lt $wanted.Count; $i++) { if ($known -notcontains $wanted[$i]) { Add-MpPreference -ExclusionPath $wanted[$i]; "added:$i;" } }
            """);
        var added = System.Text.RegularExpressions.Regex.Matches(output, @"added:(\d+);").Select(match => wanted[int.Parse(match.Groups[1].Value)]).ToList();
        var own = wanted.Where(path => added.Contains(path) || Excluded(home).Contains(path, StringComparer.OrdinalIgnoreCase));
        Directory.CreateDirectory(Path.GetDirectoryName(ListFile(home))!);
        File.WriteAllLines(ListFile(home), [.. own]);
    }

    /** <summary>Removes every exclusion added by the program; requires administrator rights.</summary> */
    public static void Clear(Home home)
    {
        if (Excluded(home) is { Count: > 0 } excluded)
        {
            Elevation.PowerShell($"Remove-MpPreference -ExclusionPath {Paths(excluded)}");
            File.Delete(ListFile(home));
        }
    }

    /** <summary>A whole drive or a user profile is too broad to leave without protection.</summary> */
    public static bool IsProject(string path)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var broad = new[] { Path.GetPathRoot(full)!, profile, Path.GetDirectoryName(profile)!, Path.Combine(profile, "Desktop"), Path.Combine(profile, "Downloads"), Path.Combine(profile, "Documents"), Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) };
        return !broad.Any(item => Path.TrimEndingDirectorySeparator(item).Equals(Path.TrimEndingDirectorySeparator(full), StringComparison.OrdinalIgnoreCase));
    }

    private static string Paths(IEnumerable<string> paths) => $"@({string.Join(", ", paths.Select(Elevation.Literal))})";
}
