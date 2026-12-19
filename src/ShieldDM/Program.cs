using Avalonia;
using ShieldDM.Models;
using ShieldDM.Services;

namespace ShieldDM;

internal sealed class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--headless", StringComparison.OrdinalIgnoreCase)))
        {
            return RunHeadlessAsync(args).GetAwaiter().GetResult();
        }

        using var singleInstance = new SingleInstanceService();
        if (!singleInstance.TryAcquireOrForward(args))
            return 0;

        App.SingleInstance = singleInstance;
        App.InitialArgs = args;

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    private static async Task<int> RunHeadlessAsync(string[] args)
    {
        string? url = null;
        string? outDir = null;
        string? cookiesPath = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--headless", StringComparison.OrdinalIgnoreCase))
                continue;
            if ((args[i] == "-o" || args[i] == "--output") && i + 1 < args.Length)
            {
                outDir = args[++i];
                continue;
            }
            if (args[i] == "--cookies" && i + 1 < args.Length)
            {
                cookiesPath = args[++i];
                continue;
            }
            if (Uri.TryCreate(args[i], UriKind.Absolute, out var u) &&
                (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
            {
                url = u.AbsoluteUri;
            }
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            Console.Error.WriteLine("Usage: ShieldDM --headless [-o <output_folder>] [--cookies <cookies.txt>] <http/https_url>");
            return 1;
        }

        var paths = new AppPathsService();
        var config = new ConfigService(paths);
        var options = config.Load();
        if (!string.IsNullOrWhiteSpace(cookiesPath))
            options.CookiesFilePath = cookiesPath;
        var db = new DatabaseService(paths);
        using var http = new HttpDownloadEngine(db, options);

        string targetDir = !string.IsNullOrWhiteSpace(outDir) ? outDir : options.DefaultSaveFolder;
        Directory.CreateDirectory(targetDir);
        string initialName = FileNameSanitizer.ExtractFromContentDisposition(null, url);
        var item = new DownloadItem
        {
            Url = url,
            FileName = initialName,
            SavePath = Path.Combine(targetDir, initialName),
            Category = "Programs",
            State = DownloadState.Downloading
        };

        Console.WriteLine($"[Headless] Downloading: {url}");
        if (HlsDownloadEngine.IsHlsUrl(url))
        {
            var log = new LogMaintenanceService(paths, db);
            var updater = new YtDlpUpdaterService(paths, log);
            using var yt = new YtDlpEngine(paths, db, options, updater);
            using var hls = new HlsDownloadEngine(paths, db, options, yt);
            await hls.StartOrResumeAsync(item);
        }
        else
        {
            await http.StartOrResumeAsync(item);
        }

        if (item.State == DownloadState.Complete)
        {
            Console.WriteLine($"[Headless] Complete: {item.SavePath} ({DownloadItem.FormatBytes(item.TotalBytes)})");
            return 0;
        }

        Console.Error.WriteLine($"[Headless] Failed ({item.State}): {item.LatestLog}");
        return 1;
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
