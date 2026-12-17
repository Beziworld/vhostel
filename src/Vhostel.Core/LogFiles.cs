namespace Vhostel.Core;

/** <summary>Maintenance of all logs, including those written directly by nginx, Apache and PHP.</summary> */
public static class LogFiles
{
    /**
     * <summary>Empties one log, or all of them when the name is empty, together with their rotated predecessors.</summary>
     * <returns>Number of released bytes.</returns>
     */
    public static long Clear(Home home, string name = "")
    {
        var directory = new DirectoryInfo(home.Logs);
        var files = directory.GetFiles("*.log").Where(file => name == "" || file.Name == name).ToList();
        if (name != "" && files.Count == 0)
        {
            throw new VhostelException("Nie ma takiego dziennika.");
        }

        var released = 0L;
        var locked = new List<string>();
        foreach (var file in files)
        {
            try
            {
                // Running programs keep their logs open, therefore the files are shortened instead of deleted.
                using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    released += stream.Length;
                    stream.SetLength(0);
                }

                var previous = new FileInfo(file.FullName + ".1");
                if (previous.Exists)
                {
                    released += previous.Length;
                    previous.Delete();
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                locked.Add(file.Name);
            }
        }

        return locked.Count == 0 ? released : throw new VhostelException($"Nie wyczyszczono: {string.Join(", ", locked)}. Plik jest zablokowany przez inny program.");
    }

    /** <summary>Sets aside large logs of programs that do not limit them on their own; called while nothing is running.</summary> */
    public static void Rotate(Home home)
    {
        foreach (var file in new DirectoryInfo(home.Logs).GetFiles("*.log").Where(file => file.Length > LogFile.MaxBytes && file.Name != "vhostel.log"))
        {
            try
            {
                File.Move(file.FullName, file.FullName + ".1", true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A file in use is left for the next start.
            }
        }
    }
}
