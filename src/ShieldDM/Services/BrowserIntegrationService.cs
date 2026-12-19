using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;
using ShieldDM.Models;

namespace ShieldDM.Services;

/// <summary>
/// Registers/unregisters the Native Messaging Host manifest (com.shielddm.native.json)
/// in HKCU for Chrome, Edge, and Firefox only when user enables browser integration.
/// </summary>
public sealed class BrowserIntegrationService
{
    public const string HostName = "com.shielddm.native";
    private readonly AppPathsService _paths;

    public BrowserIntegrationService(AppPathsService paths)
    {
        _paths = paths;
    }

    public void SyncRegistration(AppOptions options, string? chromeExtensionId = null)
    {
        if (!OperatingSystem.IsWindows()) return;

        string? hostExe = ResolveNativeHostExePath();
        if (string.IsNullOrEmpty(hostExe))
            return;

        string chromiumManifestPath = Path.Combine(_paths.DataDirectory, $"{HostName}.chromium.json");
        string firefoxManifestPath = Path.Combine(_paths.DataDirectory, $"{HostName}.firefox.json");

        if (options.IntegrateChromeEdge)
        {
            WriteChromiumManifest(chromiumManifestPath, hostExe, chromeExtensionId);
            SetRegistryKey(@"Software\Google\Chrome\NativeMessagingHosts\" + HostName, chromiumManifestPath);
            SetRegistryKey(@"Software\Microsoft\Edge\NativeMessagingHosts\" + HostName, chromiumManifestPath);
        }
        else
        {
            DeleteRegistryKey(@"Software\Google\Chrome\NativeMessagingHosts\" + HostName);
            DeleteRegistryKey(@"Software\Microsoft\Edge\NativeMessagingHosts\" + HostName);
        }

        if (options.IntegrateFirefox)
        {
            WriteFirefoxManifest(firefoxManifestPath, hostExe);
            SetRegistryKey(@"Software\Mozilla\NativeMessagingHosts\" + HostName, firefoxManifestPath);
        }
        else
        {
            DeleteRegistryKey(@"Software\Mozilla\NativeMessagingHosts\" + HostName);
        }
    }

    private static string? ResolveNativeHostExePath()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "ShieldDM.NativeHost.exe"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ShieldDM.NativeHost", "bin", "Debug", "net8.0", "ShieldDM.NativeHost.exe")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ShieldDM.NativeHost", "bin", "Release", "net8.0", "ShieldDM.NativeHost.exe"))
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static void WriteChromiumManifest(string manifestPath, string hostExePath, string? extensionId)
    {
        List<string> origins = new();
        if (!string.IsNullOrWhiteSpace(extensionId))
        {
            origins.Add($"chrome-extension://{extensionId.Trim()}/");
        }
        else if (File.Exists(manifestPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                if (doc.RootElement.TryGetProperty("allowed_origins", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray())
                    {
                        var val = el.GetString();
                        if (!string.IsNullOrWhiteSpace(val) && !val.Contains("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"))
                            origins.Add(val);
                    }
                }
            }
            catch
            {
                // Ignore malformed existing manifest
            }
        }

        if (origins.Count == 0)
            origins.Add("chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/");

        var manifest = new
        {
            name = HostName,
            description = "ShieldDM Native Messaging Host",
            path = hostExePath,
            type = "stdio",
            allowed_origins = origins
        };
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void WriteFirefoxManifest(string manifestPath, string hostExePath)
    {
        var manifest = new
        {
            name = HostName,
            description = "ShieldDM Native Messaging Host",
            path = hostExePath,
            type = "stdio",
            allowed_extensions = new[] { "shielddm@shielddm.local" }
        };
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
    }

    [SupportedOSPlatform("windows")]
    private static void SetRegistryKey(string subKey, string manifestPath)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(subKey);
            key?.SetValue(null, manifestPath);
        }
        catch
        {
            // Non-fatal
        }
    }

    [SupportedOSPlatform("windows")]
    private static void DeleteRegistryKey(string subKey)
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
        }
        catch
        {
            // Non-fatal
        }
    }
}
