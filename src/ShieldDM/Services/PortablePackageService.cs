using System;
using System.IO;
using System.IO.Compression;

namespace ShieldDM.Services;

public sealed record PortableExportResult(int FileCount, long ArchiveBytes, string OutputPath);

/// <summary>
/// Packages the running ShieldDM binaries, browser extension, and .portable marker into a portable ZIP archive.
/// </summary>
public static class PortablePackageService
{
    public static PortableExportResult ExportPortableZip(
        string sourceDirectory,
        string destinationZipPath,
        string? dataDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory))
            throw new DirectoryNotFoundException($"Source directory not found: {sourceDirectory}");
        if (string.IsNullOrWhiteSpace(destinationZipPath))
            throw new ArgumentException("Destination ZIP path is required.", nameof(destinationZipPath));

        string fullSource = Path.GetFullPath(sourceDirectory);
        string fullDest = Path.GetFullPath(destinationZipPath);
        string? destDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        string tempZip = fullDest + ".tmp";
        if (File.Exists(tempZip))
            File.Delete(tempZip);

        int count = 0;
        try
        {
            using (var fs = new FileStream(tempZip, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
            {
                // 1. Add all runtime files from sourceDirectory (skipping .pdb, existing .shielddm, temp files, and destination zip)
                foreach (string filePath in Directory.EnumerateFiles(fullSource, "*", SearchOption.AllDirectories))
                {
                    string fullFile = Path.GetFullPath(filePath);
                    if (string.Equals(fullFile, fullDest, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(fullFile, tempZip, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string rel = Path.GetRelativePath(fullSource, fullFile);
                    if (ShouldSkipRelativePath(rel))
                        continue;

                    AddFileEntry(archive, fullFile, rel.Replace('\\', '/'));
                    count++;
                }

                // 2. Always include .portable marker at archive root
                var markerEntry = archive.CreateEntry(".portable", CompressionLevel.Optimal);
                using (var writer = new StreamWriter(markerEntry.Open()))
                {
                    writer.WriteLine("ShieldDM Portable Mode Marker");
                }
                count++;

                // 3. Optionally include current options.json so user's settings carry over
                if (!string.IsNullOrWhiteSpace(dataDirectory))
                {
                    string optionsFile = Path.Combine(dataDirectory, "options.json");
                    if (File.Exists(optionsFile))
                    {
                        AddFileEntry(archive, optionsFile, ".shielddm/options.json");
                        count++;
                    }
                }
            }

            File.Move(tempZip, fullDest, overwrite: true);
            long size = new FileInfo(fullDest).Length;
            return new PortableExportResult(count, size, fullDest);
        }
        catch
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            throw;
        }
    }

    private static bool ShouldSkipRelativePath(string relativePath)
    {
        if (relativePath.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) ||
            relativePath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
            relativePath.EndsWith(".write_test", StringComparison.OrdinalIgnoreCase))
            return true;

        string normalized = relativePath.Replace('\\', '/');
        if (normalized.Equals(".portable", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals(".shielddm", StringComparison.OrdinalIgnoreCase) ||
            normalized.StartsWith(".shielddm/", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static void AddFileEntry(ZipArchive archive, string sourceFilePath, string entryName)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var src = new FileStream(sourceFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var dst = entry.Open();
        src.CopyTo(dst);
    }
}
