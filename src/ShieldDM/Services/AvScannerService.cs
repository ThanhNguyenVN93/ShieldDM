using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using ShieldDM.Models;

namespace ShieldDM.Services;

/// <summary>
/// Real Windows Post-Download AV Pipeline:
/// 1. Mark of the Web (ZoneId=3 via IAttachmentExecute / NTFS ADS fallback)
/// 2. Password-protected archive detection
/// 3. Windows AMSI (amsi.dll AmsiScanBuffer)
/// 4. Windows Defender CLI (MpCmdRun.exe)
/// 5. Optional VirusTotal SHA-256 hash lookup (no file upload)
/// </summary>
public sealed class AvScannerService : IDisposable
{
    private const int AmsiChunkBytes = 16 * 1024 * 1024; // 16 MB chunked streaming for any file size
    private readonly AppPathsService _paths;
    private readonly AppOptions _options;
    private readonly DatabaseService _db;
    private readonly HttpClient _vtClient;

    public AvScannerService(AppPathsService paths, AppOptions options, DatabaseService db)
    {
        _paths = paths;
        _options = options;
        _db = db;
        _vtClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    }

    public async Task ScanAsync(DownloadItem item, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(item.SavePath) || !File.Exists(item.SavePath))
        {
            Log(item, "AV Scan skipped: file not found on disk.");
            return;
        }

        UpdateUi(item, () =>
        {
            item.State = DownloadState.Scanning;
            item.AvState = AvSecurityState.Scanning;
            item.ThreatName = string.Empty;
        });

        try
        {
            // Ensure SHA-256 is computed
            if (string.IsNullOrWhiteSpace(item.Sha256) || item.Sha256.StartsWith("Pending", StringComparison.OrdinalIgnoreCase))
            {
                string hash = await ComputeSha256Async(item.SavePath, ct);
                UpdateUi(item, () => item.Sha256 = hash);
            }

            // Step 1: Apply Mark of the Web (ZoneId=3)
            if (_options.EnableMotW)
            {
                bool motwOk = await ApplyMotWAsync(item.SavePath, item.Url);
                UpdateUi(item, () => item.MotWApplied = motwOk);
                Log(item, motwOk
                    ? "Applied Mark of the Web (Zone.Identifier ZoneId=3)"
                    : "Warning: Could not apply Zone.Identifier ADS (filesystem may not be NTFS)");
            }

            // Step 2: Check if archive is password-protected (.zip, .rar, .7z)
            if (ArchiveShieldService.IsEncryptedArchive(item.SavePath) || IsPasswordProtectedZip(item.SavePath))
            {
                UpdateUi(item, () =>
                {
                    item.AvState = AvSecurityState.PasswordProtected;
                    item.State = DownloadState.Complete;
                });
                Log(item, "Archive is encrypted/password-protected — inner files cannot be scanned until extracted.");
                _db.UpsertDownload(item);
                return;
            }

            bool threatDetected = false;
            string detectedThreatName = string.Empty;
            bool anyLocalEngineRan = false;

            // Step 2.4: Static Heuristic Triage (Double-Extension & High PE Entropy)
            if (HasSuspiciousDoubleExtension(item.SavePath))
            {
                threatDetected = true;
                detectedThreatName = "Heuristic:DoubleExtensionSpoof";
                Log(item, $"Heuristic Alert: Suspicious double extension detected in '{Path.GetFileName(item.SavePath)}'!");
            }
            else if (IsExecutableExtension(item.SavePath))
            {
                double entropy = ComputeShannonEntropy(item.SavePath);
                if (entropy > 7.2)
                {
                    Log(item, $"Heuristic Warning: High PE entropy ({entropy:0.00}/8.0) — packed or encrypted executable.");
                }
            }

            // Step 2.5: Authenticode Digital Signature Check (detects Expiro / PE file infectors breaking signatures)
            var sigCheck = await VerifyAuthenticodeSignatureAsync(item.SavePath, ct);
            if (sigCheck.Checked)
            {
                Log(item, sigCheck.Message);
                if (sigCheck.IsTampered)
                {
                    threatDetected = true;
                    detectedThreatName = sigCheck.ThreatName;
                }
            }

            // Step 3: Windows AMSI (amsi.dll)
            if (_options.EnableAmsiScan)
            {
                var amsiOutcome = await RunAmsiScanAsync(item.SavePath, ct);
                if (amsiOutcome.Executed)
                {
                    anyLocalEngineRan = true;
                    Log(item, amsiOutcome.Message);
                    if (amsiOutcome.IsMalware)
                    {
                        threatDetected = true;
                        detectedThreatName = amsiOutcome.ThreatName;
                    }
                }
                else
                {
                    Log(item, $"AMSI fallback: {amsiOutcome.Message}");
                }
            }

            // Step 4: Windows Defender CLI (MpCmdRun.exe)
            if (!threatDetected && _options.EnableDefenderCliScan)
            {
                var defOutcome = await RunDefenderCliAsync(item.SavePath, ct);
                if (defOutcome.Executed)
                {
                    anyLocalEngineRan = true;
                    Log(item, defOutcome.Message);
                    if (defOutcome.IsMalware)
                    {
                        threatDetected = true;
                        detectedThreatName = defOutcome.ThreatName;
                    }
                }
                else
                {
                    Log(item, $"Defender CLI fallback: {defOutcome.Message}");
                }
            }

            // Step 5: Optional VirusTotal Hash Lookup
            if (!threatDetected && _options.EnableVirusTotalHashCheck && !string.IsNullOrWhiteSpace(_options.VirusTotalApiKey))
            {
                var vtOutcome = await CheckVirusTotalHashAsync(item.Sha256, _options.VirusTotalApiKey.Trim(), ct);
                UpdateUi(item, () => item.VirusTotalSummary = vtOutcome.Summary);
                Log(item, $"VirusTotal: {vtOutcome.Summary}");
                if (vtOutcome.IsMalware)
                {
                    threatDetected = true;
                    detectedThreatName = vtOutcome.ThreatName;
                }
            }
            else if (string.IsNullOrWhiteSpace(item.VirusTotalSummary) || item.VirusTotalSummary == "Not checked")
            {
                UpdateUi(item, () => item.VirusTotalSummary = _options.EnableVirusTotalHashCheck ? "Skipped (No API key)" : "Disabled");
            }

            // Finalize state
            if (threatDetected)
            {
                UpdateUi(item, () =>
                {
                    item.AvState = AvSecurityState.Blocked;
                    item.State = DownloadState.Blocked;
                    item.ThreatName = string.IsNullOrWhiteSpace(detectedThreatName) ? "Threat.Detected" : detectedThreatName;
                });
                Log(item, $"BLOCKED THREAT: {item.ThreatName}");

                if (_options.QuarantineOnThreat)
                {
                    QuarantineFile(item);
                }
            }
            else if (anyLocalEngineRan)
            {
                UpdateUi(item, () =>
                {
                    item.AvState = AvSecurityState.Clean;
                    item.State = DownloadState.Complete;
                });
                Log(item, "AV Shield verified: Clean (Safe to open)");
            }
            else
            {
                // Fallback chain: no local AV engine executed -> rely on MotW + Real-time AV
                UpdateUi(item, () =>
                {
                    item.AvState = item.MotWApplied ? AvSecurityState.MotWOnly : AvSecurityState.Pending;
                    item.State = DownloadState.Complete;
                });
                Log(item, item.MotWApplied
                    ? "MotW (ZoneId=3) applied — Waiting for Windows Real-time AV"
                    : "Local AV engines unavailable — proceed with caution");
            }

            _db.UpsertDownload(item);
        }
        catch (OperationCanceledException)
        {
            Log(item, "AV Scan cancelled.");
        }
        catch (Exception ex)
        {
            Log(item, $"AV Scan error (fallback to MotW): {ex.Message}");
            UpdateUi(item, () =>
            {
                item.AvState = item.MotWApplied ? AvSecurityState.MotWOnly : AvSecurityState.Pending;
                item.State = DownloadState.Complete;
            });
            _db.UpsertDownload(item);
        }
    }

    public bool QuarantineFile(DownloadItem item)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(item.SavePath) || !File.Exists(item.SavePath))
                return false;

            string quarantineDir = Path.Combine(_paths.DataDirectory, "Quarantine");
            Directory.CreateDirectory(quarantineDir);

            string safeName = FileNameSanitizer.Sanitize(item.FileName, "threat.bin");
            string destPath = Path.Combine(quarantineDir, $"{item.Id:N}_{safeName}.quarantined");

            if (File.Exists(destPath)) File.Delete(destPath);
            File.Move(item.SavePath, destPath);

            Log(item, $"Quarantined file to {destPath}");
            return true;
        }
        catch (Exception ex)
        {
            Log(item, $"Quarantine move failed ({ex.Message}); attempting direct delete...");
            try
            {
                if (File.Exists(item.SavePath))
                {
                    File.Delete(item.SavePath);
                    Log(item, "Infected file deleted from disk.");
                    return true;
                }
            }
            catch (Exception delEx)
            {
                Log(item, $"Failed to delete infected file: {delEx.Message}");
            }
            return false;
        }
    }

    private static async Task<bool> ApplyMotWAsync(string filePath, string sourceUrl)
    {
        if (!OperatingSystem.IsWindows()) return false;

        // Primary: NTFS Zone.Identifier Alternate Data Stream (non-blocking, deterministic)
        try
        {
            string adsPath = filePath + ":Zone.Identifier";
            var sb = new StringBuilder();
            sb.AppendLine("[ZoneTransfer]");
            sb.AppendLine("ZoneId=3");
            if (!string.IsNullOrWhiteSpace(sourceUrl) &&
                (sourceUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                 sourceUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            {
                sb.AppendLine($"HostUrl={sourceUrl}");
            }

            await File.WriteAllTextAsync(adsPath, sb.ToString(), Encoding.ASCII);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsPasswordProtectedZip(string filePath)
    {
        if (!filePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> header = stackalloc byte[8];
            if (fs.Read(header) < 8) return false;

            // Local file header signature: PK\x03\x04
            if (header[0] == 0x50 && header[1] == 0x4B && header[2] == 0x03 && header[3] == 0x04)
            {
                ushort flags = BitConverter.ToUInt16(header.Slice(6, 2));
                if ((flags & 0x0001) != 0) // Bit 0 = encrypted
                    return true;
            }
        }
        catch
        {
            // Ignore read errors
        }

        return false;
    }

    private sealed record ScanOutcome(bool Executed, bool IsMalware, string ThreatName, string Message);

    private static Task<ScanOutcome> RunAmsiScanAsync(string filePath, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromResult(new ScanOutcome(false, false, "", "Not running on Windows"));

        return Task.Run(() =>
        {
            IntPtr amsiContext = IntPtr.Zero;
            IntPtr amsiSession = IntPtr.Zero;

            try
            {
                var info = new FileInfo(filePath);
                if (info.Length == 0)
                    return new ScanOutcome(true, false, "", "AMSI: Empty file (Clean)");

                int hr = AmsiInitialize("ShieldDM", out amsiContext);
                if (hr != 0 || amsiContext == IntPtr.Zero)
                    return new ScanOutcome(false, false, "", $"AmsiInitialize failed (0x{hr:X8})");

                hr = AmsiOpenSession(amsiContext, out amsiSession);
                if (hr != 0)
                    return new ScanOutcome(false, false, "", $"AmsiOpenSession failed (0x{hr:X8})");

                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, AmsiChunkBytes);
                byte[] buffer = new byte[(int)Math.Min(AmsiChunkBytes, info.Length)];
                uint lastResult = 0;
                int chunks = 0;

                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    int read = fs.Read(buffer, 0, buffer.Length);
                    if (read == 0) break;

                    chunks++;
                    hr = AmsiScanBuffer(amsiContext, buffer, (uint)read, filePath, amsiSession, out uint result);
                    if (hr != 0)
                        return new ScanOutcome(false, false, "", $"AMSI failed on chunk {chunks} (0x{hr:X8})");

                    lastResult = result;
                    // AMSI_RESULT_DETECTED >= 32768
                    if (result >= 32768)
                    {
                        return new ScanOutcome(true, true, $"AMSI.Threat (Result={result})", $"AMSI detected malware in chunk {chunks} (Result={result})");
                    }
                }

                return new ScanOutcome(true, false, "", $"AMSI: Clean ({chunks} chunk(s), Result={lastResult})");
            }
            catch (DllNotFoundException)
            {
                return new ScanOutcome(false, false, "", "amsi.dll not found");
            }
            catch (EntryPointNotFoundException)
            {
                return new ScanOutcome(false, false, "", "AMSI entry point unavailable");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new ScanOutcome(false, false, "", ex.Message);
            }
            finally
            {
                if (amsiSession != IntPtr.Zero && amsiContext != IntPtr.Zero)
                {
                    try { AmsiCloseSession(amsiContext, amsiSession); } catch { }
                }
                if (amsiContext != IntPtr.Zero)
                {
                    try { AmsiUninitialize(amsiContext); } catch { }
                }
            }
        }, ct);
    }

    private async Task<ScanOutcome> RunDefenderCliAsync(string filePath, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            return new ScanOutcome(false, false, "", "Not running on Windows");

        string? mpCmdRun = ResolveDefenderCliPath();
        if (string.IsNullOrEmpty(mpCmdRun))
            return new ScanOutcome(false, false, "", "MpCmdRun.exe not found");

        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = mpCmdRun,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            proc.StartInfo.ArgumentList.Add("-Scan");
            proc.StartInfo.ArgumentList.Add("-ScanType");
            proc.StartInfo.ArgumentList.Add("3");
            proc.StartInfo.ArgumentList.Add("-File");
            proc.StartInfo.ArgumentList.Add(filePath);
            proc.StartInfo.ArgumentList.Add("-DisableRemediation");

            proc.Start();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(60));

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token);
            string stdout = await stdoutTask;
            string stderr = await stderrTask;

            int code = proc.ExitCode;
            if (code == 0)
            {
                return new ScanOutcome(true, false, "", "MpCmdRun.exe: ExitCode=0 (No threats found)");
            }
            if (code == 2)
            {
                if (TryParseDefenderThreatName(stdout, out string threat))
                    return new ScanOutcome(true, true, threat, $"MpCmdRun.exe: ExitCode=2 THREAT FOUND ({threat})");

                return new ScanOutcome(false, false, "", "MpCmdRun.exe skipped (Defender in passive/disabled mode)");
            }

            string detail = string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim();
            if (detail.Length > 120) detail = detail[..120] + "...";
            return new ScanOutcome(false, false, "", $"MpCmdRun.exe ExitCode={code} ({detail})");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ScanOutcome(false, false, "", "MpCmdRun.exe timed out after 60s");
        }
        catch (Exception ex)
        {
            return new ScanOutcome(false, false, "", ex.Message);
        }
    }

    private string? ResolveDefenderCliPath()
    {
        if (!string.IsNullOrWhiteSpace(_options.DefenderCliPath) && File.Exists(_options.DefenderCliPath))
            return _options.DefenderCliPath;

        string defaultPath = @"C:\Program Files\Windows Defender\MpCmdRun.exe";
        if (File.Exists(defaultPath))
            return defaultPath;

        // Modern Windows 10/11 stores updated Defender platform binaries here
        string platformRoot = @"C:\ProgramData\Microsoft\Windows Defender\Platform";
        if (Directory.Exists(platformRoot))
        {
            var latest = Directory.GetDirectories(platformRoot)
                .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                .Select(d => Path.Combine(d, "MpCmdRun.exe"))
                .FirstOrDefault(File.Exists);
            if (latest is not null)
                return latest;
        }

        return null;
    }

    private static bool TryParseDefenderThreatName(string output, out string threatName)
    {
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("Threat", StringComparison.OrdinalIgnoreCase) && trimmed.Contains(':'))
            {
                string parsed = trimmed[(trimmed.IndexOf(':') + 1)..].Trim();
                if (!string.IsNullOrWhiteSpace(parsed))
                {
                    threatName = parsed;
                    return true;
                }
            }
        }
        threatName = string.Empty;
        return false;
    }

    private sealed record VtOutcome(bool IsMalware, string ThreatName, string Summary);

    private async Task<VtOutcome> CheckVirusTotalHashAsync(string sha256, string apiKey, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://www.virustotal.com/api/v3/files/{sha256}");
            req.Headers.Add("x-apikey", apiKey);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var resp = await _vtClient.SendAsync(req, ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return new VtOutcome(false, "", "Unknown hash (not in VT database)");
            }
            if (!resp.IsSuccessStatusCode)
            {
                return new VtOutcome(false, "", $"Skipped (HTTP {(int)resp.StatusCode})");
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (doc.RootElement.TryGetProperty("data", out var data) &&
                data.TryGetProperty("attributes", out var attrs) &&
                attrs.TryGetProperty("last_analysis_stats", out var stats))
            {
                int malicious = stats.TryGetProperty("malicious", out var m) ? m.GetInt32() : 0;
                int suspicious = stats.TryGetProperty("suspicious", out var s) ? s.GetInt32() : 0;
                int harmless = stats.TryGetProperty("harmless", out var h) ? h.GetInt32() : 0;
                int undetected = stats.TryGetProperty("undetected", out var u) ? u.GetInt32() : 0;
                int total = malicious + suspicious + harmless + undetected;

                string summary = $"{malicious}/{Math.Max(1, total)} engines detected";
                if (malicious > 0)
                    return new VtOutcome(true, $"VirusTotal ({malicious} engines)", summary);

                return new VtOutcome(false, "", $"{summary} (Verified)");
            }

            return new VtOutcome(false, "", "Unexpected VT response format");
        }
        catch (Exception ex)
        {
            return new VtOutcome(false, "", $"Offline/Skipped ({ex.Message})");
        }
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private void Log(DownloadItem item, string message)
    {
        string entry = $"[{DateTime.Now:HH:mm:ss}] {message}";
        UpdateUi(item, () =>
        {
            item.LatestLog = entry;
            item.SecurityLogs.Add(entry);
        });
        _db.AddSecurityLog(item.Id, entry);
        ProcessLogService.Append(
            ProcessLogService.GetOrCreateLogFile(_paths, "AvScan", item.Id.ToString(),
                () => $"{item.FileName}_{item.Id:N}"),
            message);
    }

    private static void UpdateUi(DownloadItem item, Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    public async Task<(bool IsMalware, string ThreatName, string Detail)> ScanInnerFileAsync(string filePath, CancellationToken ct)
    {
        var sig = await VerifyAuthenticodeSignatureAsync(filePath, ct);
        if (sig.Checked && sig.IsTampered)
            return (true, sig.ThreatName, sig.Message);

        if (_options.EnableAmsiScan)
        {
            var amsi = await RunAmsiScanAsync(filePath, ct);
            if (amsi.Executed && amsi.IsMalware)
                return (true, amsi.ThreatName, amsi.Message);
        }

        return (false, "", "Clean");
    }

    public void Dispose() => _vtClient.Dispose();

    private sealed record AuthenticodeResult(bool Checked, bool IsTampered, string ThreatName, string Message);

    private static Task<AuthenticodeResult> VerifyAuthenticodeSignatureAsync(string filePath, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromResult(new AuthenticodeResult(false, false, "", ""));

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext is not (".exe" or ".msi" or ".dll" or ".sys" or ".scr" or ".ocx" or ".cab"))
            return Task.FromResult(new AuthenticodeResult(false, false, "", ""));

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var fileInfo = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                pcwszFilePath = filePath,
                hFile = IntPtr.Zero,
                pgKnownSubject = IntPtr.Zero
            };

            IntPtr pFileInfo = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            try
            {
                Marshal.StructureToPtr(fileInfo, pFileInfo, false);

                var trustData = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                    pPolicyCallbackData = IntPtr.Zero,
                    pSIPClientData = IntPtr.Zero,
                    dwUIChoice = 2, // WTD_UI_NONE
                    fdwRevocationChecks = 0, // WTD_REVOKE_NONE (fast offline hash check)
                    dwUnionChoice = 1, // WTD_CHOICE_FILE
                    pInfoStruct = pFileInfo,
                    dwStateAction = 1, // WTD_STATEACTION_VERIFY
                    hWVTStateData = IntPtr.Zero,
                    pwszURLReference = IntPtr.Zero,
                    dwProvFlags = 0x00000080, // WTD_CACHE_ONLY_URL_RETRIEVAL
                    dwUIContext = 0
                };

                Guid actionId = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
                int result = WinVerifyTrust(IntPtr.Zero, ref actionId, ref trustData);

                // Clean up state handle
                trustData.dwStateAction = 2; // WTD_STATEACTION_CLOSE
                _ = WinVerifyTrust(IntPtr.Zero, ref actionId, ref trustData);

                uint uResult = unchecked((uint)result);
                if (uResult == 0)
                {
                    return new AuthenticodeResult(true, false, "", "Authenticode: Valid digital signature");
                }
                if (uResult == 0x800B0100) // TRUST_E_NOSIGNATURE
                {
                    return new AuthenticodeResult(true, false, "", "Authenticode: Unsigned binary");
                }
                if (uResult is 0x80096010 or 0x8009200D or 0x800B0004) // BAD_DIGEST, BAD_MSG, SUBJECT_NOT_TRUSTED
                {
                    return new AuthenticodeResult(
                        true,
                        true,
                        "Tampered.InvalidSignature (Possible Expiro/Infector)",
                        $"Authenticode: INVALID/TAMPERED SIGNATURE (0x{uResult:X8}) — file modified after signing!");
                }

                return new AuthenticodeResult(true, false, "", $"Authenticode: Check returned 0x{uResult:X8}");
            }
            catch (Exception ex)
            {
                return new AuthenticodeResult(false, false, "", $"Authenticode check skipped: {ex.Message}");
            }
            finally
            {
                Marshal.FreeHGlobal(pFileInfo);
            }
        }, ct);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    public static bool HasSuspiciousDoubleExtension(string filePath)
    {
        string name = Path.GetFileName(filePath);
        if (!IsExecutableExtension(name)) return false;

        string inner = Path.GetFileNameWithoutExtension(name);
        string innerExt = Path.GetExtension(inner);
        return innerExt.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ||
               innerExt.Equals(".doc", StringComparison.OrdinalIgnoreCase) ||
               innerExt.Equals(".docx", StringComparison.OrdinalIgnoreCase) ||
               innerExt.Equals(".xls", StringComparison.OrdinalIgnoreCase) ||
               innerExt.Equals(".xlsx", StringComparison.OrdinalIgnoreCase) ||
               innerExt.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
               innerExt.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
               innerExt.Equals(".txt", StringComparison.OrdinalIgnoreCase) ||
               innerExt.Equals(".zip", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsExecutableExtension(string filePath)
    {
        string ext = Path.GetExtension(filePath);
        return ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".scr", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".bat", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".ps1", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".vbs", StringComparison.OrdinalIgnoreCase);
    }

    public static double ComputeShannonEntropy(string filePath)
    {
        var counts = new long[256];
        long total = 0;
        byte[] buf = new byte[65_536];
        using var fs = File.OpenRead(filePath);
        int read;
        while ((read = fs.Read(buf, 0, buf.Length)) > 0)
        {
            for (int i = 0; i < read; i++) counts[buf[i]]++;
            total += read;
            if (total >= 4 * 1024 * 1024) break;
        }
        if (total == 0) return 0;

        double entropy = 0;
        for (int i = 0; i < 256; i++)
        {
            if (counts[i] == 0) continue;
            double p = (double)counts[i] / total;
            entropy -= p * Math.Log2(p);
        }
        return entropy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pInfoStruct;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);

    [DllImport("amsi.dll", EntryPoint = "AmsiInitialize", CallingConvention = CallingConvention.StdCall)]
    private static extern int AmsiInitialize([MarshalAs(UnmanagedType.LPWStr)] string appName, out IntPtr amsiContext);

    [DllImport("amsi.dll", EntryPoint = "AmsiUninitialize", CallingConvention = CallingConvention.StdCall)]
    private static extern void AmsiUninitialize(IntPtr amsiContext);

    [DllImport("amsi.dll", EntryPoint = "AmsiOpenSession", CallingConvention = CallingConvention.StdCall)]
    private static extern int AmsiOpenSession(IntPtr amsiContext, out IntPtr session);

    [DllImport("amsi.dll", EntryPoint = "AmsiCloseSession", CallingConvention = CallingConvention.StdCall)]
    private static extern void AmsiCloseSession(IntPtr amsiContext, IntPtr session);

    [DllImport("amsi.dll", EntryPoint = "AmsiScanBuffer", CallingConvention = CallingConvention.StdCall)]
    private static extern int AmsiScanBuffer(
        IntPtr amsiContext,
        byte[] buffer,
        uint length,
        [MarshalAs(UnmanagedType.LPWStr)] string contentName,
        IntPtr amsiSession,
        out uint result);
}
