namespace ShieldDM.Services;

/// <summary>
/// Resolves and initializes the hidden .shielddm\ data directory (Standard or Portable with read-only fallback).
/// </summary>
public sealed class AppPathsService
{
    public string DataDirectory { get; private set; } = string.Empty;
    public string ConfigFilePath => Path.Combine(DataDirectory, "config.json");
    public string DatabaseFilePath => Path.Combine(DataDirectory, "shielddm.db");
    public string TempDirectory => Path.Combine(DataDirectory, "Temp");
    public string LogsDirectory => Path.Combine(DataDirectory, "Logs");
    public string QuarantineDirectory => Path.Combine(DataDirectory, "Quarantine");
    public bool UsedFallback { get; private set; }

    public AppPathsService(bool preferPortable = false, string? overrideDataDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideDataDirectory))
        {
            TryEnsureHiddenDirectory(overrideDataDirectory);
            DataDirectory = overrideDataDirectory;
            EnsureSubfolders();
            return;
        }
        Resolve(preferPortable);
    }

    public void Resolve(bool preferPortable)
    {
        UsedFallback = false;
        bool hasPortableMarker = File.Exists(Path.Combine(AppContext.BaseDirectory, ".portable"));
        string localAppDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ShieldDM",
            ".shielddm");

        if (preferPortable || hasPortableMarker)
        {
            string portableDir = Path.Combine(AppContext.BaseDirectory, ".shielddm");
            if (TryEnsureHiddenDirectory(portableDir))
            {
                DataDirectory = portableDir;
                EnsureSubfolders();
                return;
            }
            // Fallback to LocalAppData if portable location is read-only
            UsedFallback = true;
        }

        TryEnsureHiddenDirectory(localAppDataDir);
        DataDirectory = localAppDataDir;
        EnsureSubfolders();
    }

    private void EnsureSubfolders()
    {
        Directory.CreateDirectory(TempDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(QuarantineDirectory);
    }

    private static bool TryEnsureHiddenDirectory(string path)
    {
        try
        {
            var info = Directory.CreateDirectory(path);
            if (OperatingSystem.IsWindows())
            {
                if ((info.Attributes & FileAttributes.Hidden) == 0)
                {
                    info.Attributes |= FileAttributes.Hidden;
                }
            }
            // Verify write access
            string probe = Path.Combine(path, ".write_test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
