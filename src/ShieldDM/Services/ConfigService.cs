using System.Text.Json;
using ShieldDM.Models;

namespace ShieldDM.Services;

/// <summary>
/// Loads and saves AppOptions as JSON inside the hidden .shielddm\ directory.
/// </summary>
public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly AppPathsService _paths;

    public ConfigService(AppPathsService paths)
    {
        _paths = paths;
    }

    public AppOptions Load()
    {
        try
        {
            if (File.Exists(_paths.ConfigFilePath))
            {
                string json = File.ReadAllText(_paths.ConfigFilePath);
                var loaded = JsonSerializer.Deserialize<AppOptions>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.DataDirectory = _paths.DataDirectory;
                    if (string.IsNullOrWhiteSpace(loaded.TempDirectory))
                        loaded.TempDirectory = _paths.TempDirectory;
                    return loaded;
                }
            }
        }
        catch
        {
            // Fallback to defaults if config.json is corrupted
        }

        var defaults = new AppOptions
        {
            DataDirectory = _paths.DataDirectory,
            TempDirectory = _paths.TempDirectory
        };
        Save(defaults);
        return defaults;
    }

    public void Save(AppOptions options)
    {
        try
        {
            options.DataDirectory = _paths.DataDirectory;
            string json = JsonSerializer.Serialize(options, JsonOptions);
            File.WriteAllText(_paths.ConfigFilePath, json);
        }
        catch
        {
            // Ignore write errors gracefully
        }
    }
}
