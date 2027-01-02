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
    public const string ChromeExtensionId = "bdcbgblmpfhcainimbfbplckjbohgjem";
    public const string EdgeExtensionId = "oiahbiipeggjdjioknnmnoogfclhniii";
    private const string ChromeUpdateUrl = "https://clients2.google.com/service/update2/crx";
    private const string EdgeUpdateUrl = "https://edge.microsoft.com/extensionwebstorebase/v1/crx";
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
            SetRegistryValue($@"Software\Google\Chrome\Extensions\{ChromeExtensionId}", "update_url", ChromeUpdateUrl);
            SetRegistryValue($@"Software\Microsoft\Edge\Extensions\{EdgeExtensionId}", "update_url", EdgeUpdateUrl);
        }
        else
        {
            DeleteRegistryKey(@"Software\Google\Chrome\NativeMessagingHosts\" + HostName);
            DeleteRegistryKey(@"Software\Microsoft\Edge\NativeMessagingHosts\" + HostName);
            DeleteRegistryKey($@"Software\Google\Chrome\Extensions\{ChromeExtensionId}");
            DeleteRegistryKey($@"Software\Microsoft\Edge\Extensions\{EdgeExtensionId}");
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

    private static readonly string[] StoreExtensionIds =
    {
        EdgeExtensionId,
        ChromeExtensionId
    };

    private static void WriteChromiumManifest(string manifestPath, string hostExePath, string? extensionId)
    {
        var originsSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var storeId in StoreExtensionIds)
        {
            originsSet.Add($"chrome-extension://{storeId}/");
        }

        if (!string.IsNullOrWhiteSpace(extensionId))
        {
            originsSet.Add($"chrome-extension://{extensionId.Trim()}/");
        }

        foreach (var discoveredId in DiscoverInstalledExtensionIds())
        {
            originsSet.Add($"chrome-extension://{discoveredId}/");
        }

        if (File.Exists(manifestPath))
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
                            originsSet.Add(val);
                    }
                }
            }
            catch
            {
                // Ignore malformed existing manifest
            }
        }

        if (originsSet.Count == 0)
            originsSet.Add("chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/");

        var origins = originsSet.ToList();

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

    private static IEnumerable<string> DiscoverInstalledExtensionIds()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData)) return ids;

        string[] userDataRoots =
        {
            Path.Combine(localAppData, "Google", "Chrome", "User Data"),
            Path.Combine(localAppData, "Microsoft", "Edge", "User Data")
        };

        foreach (var root in userDataRoots)
        {
            if (!Directory.Exists(root)) continue;
            IEnumerable<string> prefFiles;
            try
            {
                prefFiles = Directory.EnumerateFiles(root, "*Preferences", SearchOption.AllDirectories)
                    .Where(f => Path.GetFileName(f) is "Preferences" or "Secure Preferences");
            }
            catch
            {
                continue;
            }

            foreach (var prefFile in prefFiles)
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(prefFile));
                    if (!doc.RootElement.TryGetProperty("extensions", out var exts) ||
                        !exts.TryGetProperty("settings", out var settings) ||
                        settings.ValueKind != JsonValueKind.Object)
                        continue;

                    foreach (var prop in settings.EnumerateObject())
                    {
                        if (prop.Name.Length != 32) continue;
                        bool isShieldDm = false;
                        if (prop.Value.TryGetProperty("path", out var pathEl) &&
                            pathEl.ValueKind == JsonValueKind.String &&
                            (pathEl.GetString()?.Contains("ShieldDM", StringComparison.OrdinalIgnoreCase) ?? false))
                        {
                            isShieldDm = true;
                        }
                        else if (prop.Value.TryGetProperty("manifest", out var mf) &&
                                 mf.TryGetProperty("name", out var nameEl) &&
                                 nameEl.ValueKind == JsonValueKind.String &&
                                 (nameEl.GetString()?.Contains("ShieldDM", StringComparison.OrdinalIgnoreCase) ?? false))
                        {
                            isShieldDm = true;
                        }

                        if (isShieldDm) ids.Add(prop.Name);
                    }
                }
                catch
                {
                    // Ignore locked or malformed browser profile files
                }
            }
        }
        return ids;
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
        SetRegistryValue(subKey, null, manifestPath);
    }

    [SupportedOSPlatform("windows")]
    private static void SetRegistryValue(string subKey, string? valueName, string value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(subKey);
            key?.SetValue(valueName, value);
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
