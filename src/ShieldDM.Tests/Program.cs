using System.IO.Compression;
using ShieldDM.Models;
using ShieldDM.Services;

string tempRoot = Path.Combine(Path.GetTempPath(), "ShieldDM_Test_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempRoot);

try
{
    Console.WriteLine("=== 1. FileNameSanitizer Tests ===");
    Assert(FileNameSanitizer.Sanitize("../../evil.exe") == "evil.exe", "Path traversal failed");
    Assert(!FileNameSanitizer.Sanitize("invoice_\u202Efdp.exe").Contains('\u202E'), "Unicode RLO not stripped");
    Assert(FileNameSanitizer.Sanitize("CON.txt") == "_CON.txt", "Reserved device name failed");
    Assert(FileNameSanitizer.ExtractFromContentDisposition("attachment; filename*=UTF-8''hello%20world.zip", "https://example.com/a") == "hello world.zip", "RFC 5987 failed");
    Assert(FileNameSanitizer.ExtractFromContentDisposition("attachment; FILENAME*=utf-8'en'report%20v2.pdf", "https://example.com/a") == "report v2.pdf", "RFC 5987 case/lang failed");
    Assert(FileNameSanitizer.ExtractFromContentDisposition("attachment; filename=\"50%off;sale.pdf\"", "https://example.com/a") == "50%off;sale.pdf", "Literal percent/semicolon filename failed");
    Console.WriteLine("PASS: FileNameSanitizer");

    Console.WriteLine("=== 2. AvScannerService (MotW + AMSI + Defender CLI) Tests ===");
    var paths = new AppPathsService(preferPortable: false, overrideDataDirectory: Path.Combine(tempRoot, ".shielddm_test"));
    var options = new AppOptions
    {
        EnableMotW = true,
        EnableAmsiScan = true,
        EnableDefenderCliScan = true, // Verifies passive-mode fallback when 3rd-party AV (Kaspersky) is active
        EnableVirusTotalHashCheck = false,
        QuarantineOnThreat = false
    };
    var db = new DatabaseService(paths);
    using var av = new AvScannerService(paths, options, db);

    string testFile = Path.Combine(tempRoot, "benign_test.txt");
    await File.WriteAllTextAsync(testFile, "Hello ShieldDM AV Pipeline!");

    var item = new DownloadItem
    {
        FileName = "benign_test.txt",
        Url = "https://example.com/benign_test.txt",
        SavePath = testFile,
        State = DownloadState.Complete
    };
    db.UpsertDownload(item);

    await av.ScanAsync(item);
    Console.WriteLine($"AV State: {item.AvState}, MotW: {item.MotWApplied}, SHA256: {item.Sha256[..12]}...");
    foreach (var log in item.SecurityLogs) Console.WriteLine("  " + log);

    Assert(item.MotWApplied, "MotW was not applied");
    string ads = await File.ReadAllTextAsync(testFile + ":Zone.Identifier");
    Assert(ads.Contains("ZoneId=3"), "Zone.Identifier ADS missing ZoneId=3");
    Assert(item.AvState is AvSecurityState.Clean or AvSecurityState.MotWOnly, $"Unexpected AV state: {item.AvState}");
    Console.WriteLine("PASS: AvScannerService");

    Console.WriteLine("=== 2b. Authenticode Signature Check (Expiro/Tamper Defense) ===");
    string signedSrc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
    if (File.Exists(signedSrc))
    {
        string signedCopy = Path.Combine(tempRoot, "dotnet_copy.exe");
        File.Copy(signedSrc, signedCopy);
        var exeItem = new DownloadItem
        {
            FileName = "dotnet_copy.exe",
            Url = "https://example.com/dotnet_copy.exe",
            SavePath = signedCopy,
            State = DownloadState.Complete
        };
        db.UpsertDownload(exeItem);
        await av.ScanAsync(exeItem);
        Assert(exeItem.SecurityLogs.Any(l => l.Contains("Authenticode: Valid digital signature")),
            $"Expected valid signature log, got: {string.Join(" | ", exeItem.SecurityLogs)}");
        db.DeleteDownload(exeItem.Id);
        Console.WriteLine("PASS: Authenticode valid signature verified");
    }

    Console.WriteLine("=== 3. AutoUnpackService (Clean Zip + Zip Slip Protection) Tests ===");
    var unpack = new AutoUnpackService(options, db, paths);

    // 3a. Clean zip
    string cleanZip = Path.Combine(tempRoot, "clean_pkg.zip");
    using (var z = ZipFile.Open(cleanZip, ZipArchiveMode.Create))
    {
        var e = z.CreateEntry("subdir/readme.txt");
        using var w = new StreamWriter(e.Open());
        w.Write("Safe content");
    }
    var cleanZipItem = new DownloadItem { FileName = "clean_pkg.zip", SavePath = cleanZip, AvState = AvSecurityState.Clean };
    db.UpsertDownload(cleanZipItem);
    await unpack.TryUnpackIfCleanAsync(cleanZipItem);
    string expectedExtracted = Path.Combine(tempRoot, "clean_pkg", "subdir", "readme.txt");
    Assert(File.Exists(expectedExtracted), "Clean zip was not extracted");
    Console.WriteLine("PASS: Clean zip extracted");

    // 3b. Zip Slip attack
    string evilZip = Path.Combine(tempRoot, "zipslip.zip");
    using (var z = ZipFile.Open(evilZip, ZipArchiveMode.Create))
    {
        var e = z.CreateEntry("../../escaped_payload.txt");
        using var w = new StreamWriter(e.Open());
        w.Write("Evil");
    }
    var evilZipItem = new DownloadItem { FileName = "zipslip.zip", SavePath = evilZip, AvState = AvSecurityState.Clean };
    db.UpsertDownload(evilZipItem);
    await unpack.TryUnpackIfCleanAsync(evilZipItem);
    Assert(!File.Exists(Path.Combine(tempRoot, "escaped_payload.txt")), "Zip Slip was NOT blocked!");
    Assert(evilZipItem.LatestLog.Contains("Zip Slip blocked"), $"Expected Zip Slip log, got: {evilZipItem.LatestLog}");
    Console.WriteLine("PASS: Zip Slip blocked");

    Console.WriteLine("=== 4. BandwidthLimiter Tests ===");
    var limitOpts = new AppOptions { SpeedLimitKbPerSec = 100 }; // 100 KB/s
    var limiter = new BandwidthLimiter(limitOpts);
    var sw = System.Diagnostics.Stopwatch.StartNew();
    await limiter.ThrottleAsync(64 * 1024, CancellationToken.None);
    Assert(sw.ElapsedMilliseconds >= 400, $"Expected throttling delay >= 400ms for 64KB at 100KB/s, got {sw.ElapsedMilliseconds}ms");
    limitOpts.SpeedLimitKbPerSec = 0; // Unlimited
    var swUnlim = System.Diagnostics.Stopwatch.StartNew();
    await limiter.ThrottleAsync(512 * 1024, CancellationToken.None);
    swUnlim.Stop();
    Assert(swUnlim.ElapsedMilliseconds < 100, $"Expected unlimited mode to be instant, got {swUnlim.ElapsedMilliseconds}ms");
    sw.Stop();
    Console.WriteLine($"PASS: BandwidthLimiter (throttled {sw.ElapsedMilliseconds}ms, unlimited {swUnlim.ElapsedMilliseconds}ms)");

    Console.WriteLine("=== 5. RemoteWebUiService Tests ===");
    var webOpts = new AppOptions { EnableRemoteWebUi = true, RemoteWebUiPort = 16808, RemoteWebUiToken = "testtoken123" };
    using var webUi = new RemoteWebUiService(webOpts, () => [], _ => { }, () => { }, () => { });
    Assert(webUi.Start(), "RemoteWebUi failed to start");
    using (var http = new HttpClient())
    {
        var unauth = await http.GetAsync($"http://127.0.0.1:{webUi.BoundPort}/");
        Assert(unauth.StatusCode == System.Net.HttpStatusCode.Unauthorized, "Expected 401 without token");
        var auth = await http.GetAsync($"http://127.0.0.1:{webUi.BoundPort}/?token=testtoken123");
        Assert(auth.IsSuccessStatusCode, "Expected 200 with token");
    }
    Console.WriteLine("PASS: RemoteWebUiService (401 guard + 200 WebUI)");

    Console.WriteLine("=== 6. LogMaintenanceService (Log Rotation) Tests ===");
    var logMaint = new LogMaintenanceService(paths, db) { MaxLogFileBytes = 64 };
    logMaint.WriteAppLog("First log line that exceeds sixty four bytes easily for rotation test");
    logMaint.WriteAppLog("Second log line triggers rotation to shielddm.log.1");
    Assert(File.Exists(logMaint.CurrentLogPath + ".1"), "Log rotation did not create .1 archive");
    Console.WriteLine("PASS: LogMaintenanceService (rotation verified)");

    Console.WriteLine("=== 7. BatchRenameService Tests ===");
    var brOpts = new AppOptions { EnableBatchRename = true, BatchRenameTemplate = "{date}_{domain}_{name}.{ext}" };
    string renamed = BatchRenameService.ApplyTemplate("installer.exe", "https://www.github.com/files/installer.exe", brOpts);
    Assert(renamed.EndsWith("_github.com_installer.exe") && renamed.StartsWith(DateTime.Now.ToString("yyyy-MM-dd")),
        $"Unexpected renamed output: {renamed}");
    Console.WriteLine($"PASS: BatchRenameService ({renamed})");

    Console.WriteLine("=== 8. BackupService Tests ===");
    string backupPath = Path.Combine(tempRoot, "shielddm_backup.json");
    BackupService.ExportBackup(backupPath, options, [item]);
    var (impOpts, impItems) = BackupService.ImportBackup(backupPath);
    Assert(impOpts is not null && impItems.Count == 1 && impItems[0].FileName == item.FileName, "Backup round-trip failed");
    Console.WriteLine("PASS: BackupService (export + import verified)");

    Console.WriteLine("=== 9. MetalinkService Tests ===");
    string sampleMeta4 = """
        <metalink xmlns="urn:ietf:params:xml:ns:metalink">
          <file name="ubuntu-24.04.iso">
            <hash type="sha-256">abcd1234abcd1234</hash>
            <url>https://mirror1.example.com/ubuntu.iso</url>
            <url>https://mirror2.example.com/ubuntu.iso</url>
          </file>
        </metalink>
        """;
    var pkg = MetalinkService.ParseXml(sampleMeta4);
    Assert(pkg is not null && pkg.FileName == "ubuntu-24.04.iso" && pkg.Urls.Count == 2 && pkg.Sha256 == "abcd1234abcd1234",
        "Metalink parse failed");
    Console.WriteLine("PASS: MetalinkService (.meta4 parsed)");

    Console.WriteLine("=== 10. NetworkMeteredService Tests ===");
    bool metered = NetworkMeteredService.IsMeteredConnection();
    Console.WriteLine($"PASS: NetworkMeteredService (IsMetered={metered})");

    Console.WriteLine("=== 11. PortablePackageService Tests ===");
    string portSrc = Path.Combine(tempRoot, "port_src");
    string portExt = Path.Combine(portSrc, "Extension");
    string portData = Path.Combine(tempRoot, "port_data");
    Directory.CreateDirectory(portExt);
    Directory.CreateDirectory(portData);
    File.WriteAllText(Path.Combine(portSrc, "ShieldDM.exe"), "MZ_DUMMY");
    File.WriteAllText(Path.Combine(portSrc, "ShieldDM.pdb"), "PDB_SKIP");
    File.WriteAllText(Path.Combine(portExt, "manifest.json"), "{}");
    File.WriteAllText(Path.Combine(portData, "options.json"), "{\"PortableHiddenFolderMode\":true}");
    string portZip = Path.Combine(tempRoot, "ShieldDM-Portable-Test.zip");
    var exportRes = PortablePackageService.ExportPortableZip(portSrc, portZip, portData);
    Assert(File.Exists(portZip) && exportRes.FileCount == 4, $"Unexpected export count: {exportRes.FileCount}");
    using (var z = System.IO.Compression.ZipFile.OpenRead(portZip))
    {
        var names = z.Entries.Select(e => e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert(names.Contains(".portable"), "Missing .portable marker in ZIP");
        Assert(names.Contains("ShieldDM.exe"), "Missing ShieldDM.exe in ZIP");
        Assert(names.Contains("Extension/manifest.json"), "Missing Extension/manifest.json in ZIP");
        Assert(names.Contains(".shielddm/options.json"), "Missing .shielddm/options.json in ZIP");
        Assert(!names.Contains("ShieldDM.pdb"), "PDB should be excluded from Portable ZIP");
    }
    Console.WriteLine($"PASS: PortablePackageService ({exportRes.FileCount} files packaged)");

    Console.WriteLine("=== 12. ChecksumVerifier Tests ===");
    string csumFile = Path.Combine(tempRoot, "checksum_test.bin");
    await File.WriteAllTextAsync(csumFile, "shielddm-check");
    string expectedSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(csumFile))).ToLowerInvariant();
    string expectedMd5 = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(File.ReadAllBytes(csumFile))).ToLowerInvariant();
    var shaRes = await ChecksumVerifier.VerifyFileAsync(csumFile, $"sha256:{expectedSha256}");
    Assert(shaRes.IsValid && shaRes.Algorithm == "SHA-256", "SHA-256 verification failed");
    var md5Res = await ChecksumVerifier.VerifyFileAsync(csumFile, expectedMd5.ToUpperInvariant());
    Assert(md5Res.IsValid && md5Res.Algorithm == "MD5", "MD5 verification failed");
    var badRes = await ChecksumVerifier.VerifyFileAsync(csumFile, new string('0', 64));
    Assert(!badRes.IsValid, "Checksum mismatch was not detected");
    Console.WriteLine("PASS: ChecksumVerifier (SHA-256, MD5, mismatch)");

    Console.WriteLine("=== 13. SparseFileHelper Tests ===");
    string sparsePath = Path.Combine(tempRoot, "sparse_test.part");
    using (var sfh = File.OpenHandle(sparsePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, FileOptions.Asynchronous))
    {
        bool marked = SparseFileHelper.TryMarkSparse(sfh);
        RandomAccess.SetLength(sfh, 1024 * 1024);
        Assert(new FileInfo(sparsePath).Length == 1024 * 1024, "Sparse file length mismatch");
        Console.WriteLine($"PASS: SparseFileHelper (marked={marked}, len=1MB)");
    }

    Console.WriteLine("=== 14. HostPolicyHelper (Per-Host Limit & 429 Backoff) Tests ===");
    string rules = "rapidshare.com: 2\nmega.nz: 4";
    Assert(HostPolicyHelper.GetMaxConnectionsForUrl("https://dl1.mega.nz/file.zip", 8, rules) == 4, "Subdomain host limit failed");
    Assert(HostPolicyHelper.GetMaxConnectionsForUrl("https://github.com/file.zip", 8, rules) == 8, "Default host limit failed");
    using (var resp429 = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests))
    {
        resp429.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(5));
        var delay = HostPolicyHelper.GetCongestionDelay(resp429, 1);
        Assert(delay == TimeSpan.FromSeconds(5), $"Expected 5s Retry-After, got {delay}");
    }
    Console.WriteLine("PASS: HostPolicyHelper");

    Console.WriteLine("=== 15. CookieJarService, ProxyPacService & SpeedHistory Tests ===");
    string cookieFile = Path.Combine(tempRoot, "cookies.txt");
    long futureEpoch = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds();
    await File.WriteAllTextAsync(cookieFile, $".example.com\tTRUE\t/\tTRUE\t{futureEpoch}\tsession\tabc123\n.example.com\tTRUE\t/\tFALSE\t1000\told\texpired\n");
    var jar = CookieJarService.LoadFromFile(cookieFile);
    string cookieHdr = CookieJarService.BuildCookieHeader(jar, new Uri("https://dl.example.com/file.zip"));
    Assert(cookieHdr == "session=abc123", $"Unexpected cookie header: {cookieHdr}");
    var pacProxy = ProxyPacService.ResolveFromPacText("function FindProxyForURL(url, host) { return \"PROXY 127.0.0.1:8888; DIRECT\"; }");
    Assert(pacProxy is System.Net.WebProxy wp && wp.Address?.Port == 8888, "PAC proxy parse failed");
    var telemetryItem = new DownloadItem();
    for (int s = 0; s < 65; s++) telemetryItem.RecordSpeedSample(s * 1024);
    Assert(telemetryItem.SpeedHistory.Count == 60 && telemetryItem.SpeedHistory[0] == 5 * 1024, "SpeedHistory ring buffer failed");
    Console.WriteLine("PASS: CookieJarService, ProxyPacService & SpeedHistory");

    Console.WriteLine("=== 16. HttpDownloadEngine E2E Integration Test (Local HttpListener) ===");
    {
        byte[] payload = new byte[2 * 1024 * 1024]; // 2 MB test payload
        new Random(42).NextBytes(payload);
        string expectedSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)).ToLowerInvariant();

        int port = 16909;
        using var listener = new System.Net.HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        using var serverCts = new CancellationTokenSource();
        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                try
                {
                    var ctx = await listener.GetContextAsync();
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            ctx.Response.Headers.Add("Accept-Ranges", "bytes");
                            ctx.Response.Headers.Add("Content-Disposition", "attachment; filename*=UTF-8''e2e%20test.bin");
                            ctx.Response.Headers.Add("ETag", "\"e2e-v1\"");

                            if (ctx.Request.HttpMethod == "HEAD")
                            {
                                ctx.Response.ContentLength64 = payload.Length;
                                ctx.Response.StatusCode = 200;
                                ctx.Response.Close();
                                return;
                            }

                            string? rangeHdr = ctx.Request.Headers["Range"];
                            if (!string.IsNullOrEmpty(rangeHdr) && rangeHdr.StartsWith("bytes="))
                            {
                                var parts = rangeHdr["bytes=".Length..].Split('-');
                                long start = long.Parse(parts[0]);
                                long end = string.IsNullOrEmpty(parts[1]) ? payload.Length - 1 : long.Parse(parts[1]);
                                int len = (int)(end - start + 1);
                                ctx.Response.StatusCode = 206;
                                ctx.Response.Headers.Add("Content-Range", $"bytes {start}-{end}/{payload.Length}");
                                ctx.Response.ContentLength64 = len;
                                await ctx.Response.OutputStream.WriteAsync(payload, (int)start, len);
                            }
                            else
                            {
                                ctx.Response.StatusCode = 200;
                                ctx.Response.ContentLength64 = payload.Length;
                                await ctx.Response.OutputStream.WriteAsync(payload);
                            }
                            ctx.Response.Close();
                        }
                        catch { }
                    });
                }
                catch { break; }
            }
        });

        var e2eOpts = new AppOptions { MaxConnectionsPerFile = 4 };
        using var engine = new HttpDownloadEngine(db, e2eOpts, paths);
        string e2eSave = Path.Combine(tempRoot, "initial.bin");
        var e2eItem = new DownloadItem
        {
            Url = $"http://127.0.0.1:{port}/download",
            FileName = "download.bin",
            SavePath = e2eSave,
            ExpectedChecksum = expectedSha
        };

        await engine.StartOrResumeAsync(e2eItem);
        serverCts.Cancel();
        listener.Stop();

        Assert(e2eItem.State == DownloadState.Complete, $"E2E download failed: {e2eItem.State} ({e2eItem.LatestLog})");
        Assert(e2eItem.FileName == "e2e test.bin", $"Expected 'e2e test.bin', got '{e2eItem.FileName}'");
        Assert(e2eItem.Sha256 == expectedSha, "E2E SHA-256 mismatch");
        Assert(db.FindCompletedByUrl(e2eItem.Url) is not null, "Deduplication FindCompletedByUrl failed");
        db.DeleteDownload(e2eItem.Id);
        Console.WriteLine("PASS: HttpDownloadEngine E2E (Multi-segment + RFC5987 + Checksum + Dedup)");
    }

    Console.WriteLine("=== 16b. HttpDownloadEngine Fail-Fast Tests (Permanent HTTP Error + Disguised Error Page) ===");
    {
        int port = 16910;
        using var listener = new System.Net.HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        using var serverCts = new CancellationTokenSource();
        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                try
                {
                    var ctx = await listener.GetContextAsync();
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            if (ctx.Request.Url!.AbsolutePath == "/notfound")
                            {
                                if (ctx.Request.HttpMethod == "HEAD")
                                {
                                    // Probe succeeds (file "exists" at probe time) so the engine
                                    // enters the segmented-download retry loop, then the actual
                                    // GET for bytes returns 404 — the case the fail-fast fix targets.
                                    ctx.Response.Headers.Add("Accept-Ranges", "bytes");
                                    ctx.Response.ContentLength64 = 1024;
                                    ctx.Response.StatusCode = 200;
                                }
                                else
                                {
                                    ctx.Response.StatusCode = 404;
                                }
                                ctx.Response.Close();
                            }
                            else if (ctx.Request.Url.AbsolutePath == "/disguised")
                            {
                                if (ctx.Request.HttpMethod == "HEAD")
                                {
                                    ctx.Response.Headers.Add("Accept-Ranges", "bytes");
                                    ctx.Response.ContentType = "text/html";
                                    ctx.Response.ContentLength64 = 39;
                                    ctx.Response.StatusCode = 200;
                                    ctx.Response.Close();
                                }
                                else
                                {
                                    byte[] html = System.Text.Encoding.UTF8.GetBytes("<html><body>File removed</body></html>");
                                    ctx.Response.ContentType = "text/html";
                                    ctx.Response.Headers.Add("Accept-Ranges", "bytes");
                                    ctx.Response.StatusCode = 206;
                                    ctx.Response.Headers.Add("Content-Range", $"bytes 0-{html.Length - 1}/{html.Length}");
                                    ctx.Response.ContentLength64 = html.Length;
                                    ctx.Response.OutputStream.Write(html);
                                    ctx.Response.Close();
                                }
                            }
                            else
                            {
                                ctx.Response.StatusCode = 404;
                                ctx.Response.Close();
                            }
                        }
                        catch { }
                    });
                }
                catch { break; }
            }
        });

        var ffOpts = new AppOptions { MaxConnectionsPerFile = 1 };
        using var ffEngine = new HttpDownloadEngine(db, ffOpts, paths);

        var notFoundItem = new DownloadItem
        {
            Url = $"http://127.0.0.1:{port}/notfound",
            FileName = "missing.bin",
            SavePath = Path.Combine(tempRoot, "missing.bin")
        };
        var sw404 = System.Diagnostics.Stopwatch.StartNew();
        await ffEngine.StartOrResumeAsync(notFoundItem);
        sw404.Stop();
        Assert(notFoundItem.State == DownloadState.Error, $"Expected Error state for 404, got {notFoundItem.State}");
        Assert(sw404.ElapsedMilliseconds < 5000, $"404 should fail fast without 10x backoff retries, took {sw404.ElapsedMilliseconds}ms");
        db.DeleteDownload(notFoundItem.Id);
        Console.WriteLine($"PASS: Permanent HTTP 404 fails fast ({sw404.ElapsedMilliseconds}ms, no wasted retries)");

        var disguisedItem = new DownloadItem
        {
            Url = $"http://127.0.0.1:{port}/disguised",
            FileName = "payload.zip",
            SavePath = Path.Combine(tempRoot, "payload.zip")
        };
        var swDisguised = System.Diagnostics.Stopwatch.StartNew();
        await ffEngine.StartOrResumeAsync(disguisedItem);
        swDisguised.Stop();
        Assert(disguisedItem.State == DownloadState.Error, $"Expected Error state for disguised HTML page, got {disguisedItem.State}");
        Assert(!File.Exists(disguisedItem.SavePath), "Disguised HTML page should not have been saved as the final .zip file");
        Assert(disguisedItem.LatestLog.Contains("placeholder page") || disguisedItem.SecurityLogs.Any(l => l.Contains("placeholder page")),
            $"Expected disguised-page log, got: {disguisedItem.LatestLog}");
        db.DeleteDownload(disguisedItem.Id);
        Console.WriteLine($"PASS: Disguised HTML error page rejected ({swDisguised.ElapsedMilliseconds}ms)");

        serverCts.Cancel();
        listener.Stop();
    }

    Console.WriteLine("=== 17. ShieldDM.NativeHost IPC Framing Integration Test ===");
    {
        string nativeHostDll = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ShieldDM.NativeHost", "bin", "Debug", "net8.0", "ShieldDM.NativeHost.dll"));
        if (File.Exists(nativeHostDll))
        {
            using var nhProc = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "dotnet",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true
                }
            };
            nhProc.StartInfo.ArgumentList.Add(nativeHostDll);
            nhProc.Start();

            static async Task<string> RoundTripNativeAsync(Stream stdin, Stream stdout, string jsonReq)
            {
                byte[] reqBytes = System.Text.Encoding.UTF8.GetBytes(jsonReq);
                byte[] lenBuf = new byte[4];
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(lenBuf, reqBytes.Length);
                await stdin.WriteAsync(lenBuf);
                await stdin.WriteAsync(reqBytes);
                await stdin.FlushAsync();

                await stdout.ReadExactlyAsync(lenBuf);
                int respLen = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
                byte[] respBytes = new byte[respLen];
                await stdout.ReadExactlyAsync(respBytes);
                return System.Text.Encoding.UTF8.GetString(respBytes);
            }

            string pingResp = await RoundTripNativeAsync(nhProc.StandardInput.BaseStream, nhProc.StandardOutput.BaseStream, "{\"action\":\"ping\"}");
            Assert(pingResp.Contains("\"ok\":true"), $"NativeHost ping failed: {pingResp}");

            string badUrlResp = await RoundTripNativeAsync(nhProc.StandardInput.BaseStream, nhProc.StandardOutput.BaseStream, "{\"action\":\"download\",\"url\":\"javascript:alert(1)\"}");
            Assert(badUrlResp.Contains("\"ok\":false"), $"NativeHost should reject javascript: URL: {badUrlResp}");

            nhProc.StandardInput.Close();
            await nhProc.WaitForExitAsync();
            Console.WriteLine("PASS: ShieldDM.NativeHost IPC Framing & URL Scheme Guard");
        }
        else
        {
            Console.WriteLine($"SKIP: NativeHost DLL not found at {nativeHostDll}");
        }
    }

    Console.WriteLine("=== 18. SmartUrlRewriter, BatchLinkExtractor & Static PE Triage Tests ===");
    Assert(SmartUrlRewriter.Rewrite("https://github.com/subhra74/xdm/blob/master/README.md") == "https://raw.githubusercontent.com/subhra74/xdm/master/README.md", "GitHub blob rewrite failed");
    Assert(SmartUrlRewriter.Rewrite("https://www.dropbox.com/s/abc/app.zip?dl=0") == "https://www.dropbox.com/s/abc/app.zip?dl=1", "Dropbox dl=0 rewrite failed");
    Assert(SmartUrlRewriter.Rewrite("https://drive.google.com/file/d/1AbC_xYz/view?usp=sharing") == "https://drive.google.com/uc?export=download&id=1AbC_xYz", "GDrive rewrite failed");

    var extractedUrls = BatchLinkExtractor.ExtractUrls("Check (https://example.com/a.zip), and https://example.com/b.iso; also magnet:?xt=urn:btih:123456");
    Assert(extractedUrls.Count == 3, $"Expected 3 extracted URLs, got {extractedUrls.Count}");

    Assert(AvScannerService.HasSuspiciousDoubleExtension("invoice.pdf.exe"), "Double extension spoof not detected");
    Assert(!AvScannerService.HasSuspiciousDoubleExtension("setup.v2.exe"), "False positive on normal versioned .exe");
    string highEntFile = Path.Combine(tempRoot, "random_packed.exe");
    byte[] randBytes = new byte[65_536];
    new Random(99).NextBytes(randBytes);
    await File.WriteAllBytesAsync(highEntFile, randBytes);
    double ent = AvScannerService.ComputeShannonEntropy(highEntFile);
    Assert(ent > 7.5, $"Expected high entropy > 7.5 for random bytes, got {ent:0.00}");
    Console.WriteLine($"PASS: SmartUrlRewriter, BatchLinkExtractor & Static Triage (entropy={ent:0.00})");

    Console.WriteLine("=== 19. AppUpdaterService Tests ===");
    Assert(AppUpdaterService.IsNewerVersion("v1.2.0", new Version(1, 0, 0)), "Semver v1.2.0 should be newer than 1.0.0");
    Assert(!AppUpdaterService.IsNewerVersion("v1.0.0", new Version(1, 0, 0)), "Semver v1.0.0 should not be newer than 1.0.0");
    string sampleSums = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  ShieldDM.exe\nbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb  ShieldDM-Portable-1.0.0.zip";
    Assert(AppUpdaterService.ExtractSha256ForFile(sampleSums, "ShieldDM-Portable-1.0.0.zip") == new string('b', 64), "Checksum extraction failed");
    Assert(AppUpdaterService.ParseTagFromReleasesRedirectUrl("https://github.com/shielddm/shielddm/releases/tag/v1.2.3") == "v1.2.3", "HTML redirect tag parse failed");
    Console.WriteLine("PASS: AppUpdaterService");

    db.DeleteDownload(item.Id);
    db.DeleteDownload(cleanZipItem.Id);
    db.DeleteDownload(evilZipItem.Id);

    Console.WriteLine("\nALL TESTS PASSED!");
}
finally
{
    try { Directory.Delete(tempRoot, recursive: true); } catch { }
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new Exception("ASSERTION FAILED: " + message);
}
