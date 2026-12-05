using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;

namespace CodeProject.AI.Server.Security
{
    /// <summary>Validates ZIP destinations before extracting packages into a trusted root.</summary>
    public static class PackageArchiveSafety
    {
        private const int MaxEntries = 50000;
        private const long MaxExpandedBytes = 20L * 1024 * 1024 * 1024;

        /// <summary>Checks a portable single module directory name.</summary>
        public static bool IsSafeModuleId([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? id)
        {
            if (string.IsNullOrEmpty(id) || id == "." || id == ".." || id.EndsWith('.') || id.Length > 128)
                return false;
            foreach (char c in id)
                if (!char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_' && c != '.')
                    return false;
            return true;
        }

        private static void CheckExistingPath(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Package destination contains a symbolic link or reparse point.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }

        private static void CheckDestination(string root, string relative)
        {
            CheckExistingPath(root);
            string current = root;
            foreach (string part in relative.Split('/'))
            {
                current = Path.Combine(current, part);
                CheckExistingPath(current);
            }
        }

        /// <summary>Preflights every entry and extracts regular files using confined destinations.</summary>
        public static Collection<string> Extract(ZipArchive archive, string extractDirectory)
        {
            string root = Path.GetFullPath(extractDirectory);
            string prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
            if (archive.Entries.Count > MaxEntries)
                throw new InvalidDataException("Package contains too many entries.");

            var entries = new List<(ZipArchiveEntry Entry, string Relative, string Destination)>();
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            CheckExistingPath(root);
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string raw = entry.FullName.Replace('\\', '/');
                bool directory = raw.EndsWith('/');
                string relative = directory ? raw[..^1] : raw;
                string[] parts = relative.Split('/');
                foreach (string part in parts)
                {
                    if (string.IsNullOrWhiteSpace(part) || part == "." || part == ".." ||
                        part.EndsWith('.') || part.EndsWith(' ') ||
                        part.IndexOfAny(new[] { ':', '*', '?', '"', '<', '>', '|', '\0' }) >= 0)
                        throw new InvalidDataException("Unsafe package entry path.");
                }
                // Reject Unix symlinks and special file types, and DOS reparse points.
                int mode = (entry.ExternalAttributes >> 16) & 0xF000;
                if ((mode != 0 && mode != 0x8000 && mode != 0x4000) ||
                    (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Unsupported package entry type.");
                if ((mode == 0x4000 && !directory) || (directory && entry.Length != 0))
                    throw new InvalidDataException("Invalid package directory entry.");
                string destination = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!destination.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    throw new InvalidDataException("Package entry escapes its extraction directory.");
                CheckDestination(root, relative);
                for (int i = 1; i < parts.Length; i++)
                {
                    string parent = string.Join("/", parts, 0, i);
                    if (files.Contains(parent))
                        throw new InvalidDataException("Package file/directory conflict.");
                    directories.Add(parent);
                }
                if (directory)
                {
                    if (files.Contains(relative))
                        throw new InvalidDataException("Package file/directory conflict.");
                    directories.Add(relative);
                    continue;
                }
                if (!files.Add(relative) || directories.Contains(relative))
                    throw new InvalidDataException("Duplicate or conflicting package file.");
                if (entry.Length < 0 || entry.Length > MaxExpandedBytes - total)
                    throw new InvalidDataException("Package exceeds expanded size limit.");
                total += entry.Length;
                entries.Add((entry, relative, destination));
            }

            var extracted = new Collection<string>();
            foreach (var item in entries)
            {
                CheckDestination(root, item.Relative);
                Directory.CreateDirectory(Path.GetDirectoryName(item.Destination)!);
                // Write a temporary sibling and rename instead of truncating an existing hard-linked file.
                string temporary = item.Destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    item.Entry.ExtractToFile(temporary, false);
                    CheckDestination(root, item.Relative);
                    File.Move(temporary, item.Destination, true);
                    extracted.Add(item.Destination);
                }
                finally
                {
                    if (File.Exists(temporary))
                        File.Delete(temporary);
                }
            }
            return extracted;
        }
    }
}
