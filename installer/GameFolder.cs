using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

internal static class GameFolder
{
    private const string SteamRegistryKey = @"SOFTWARE\Valve\Steam";
    private const string QuotedValue = "\"(?<value>(?:[^\"\\\\\r\n]|\\\\.)*)\"";
    private static readonly Regex LibraryEntry = new Regex(@"^[ \t]*""(?:path|\d+)""[ \t]+" + QuotedValue,
        RegexOptions.Multiline | RegexOptions.IgnoreCase);
    private static readonly Regex InstallDirectory = new Regex(@"^[ \t]*""installdir""[ \t]+" + QuotedValue,
        RegexOptions.Multiline | RegexOptions.IgnoreCase);
    private static readonly Regex AppId = new Regex(@"^[ \t]*""appid""[ \t]+" + QuotedValue,
        RegexOptions.Multiline | RegexOptions.IgnoreCase);

    internal static string Resolve(string input)
    {
        string text = (input ?? "").Trim().Trim('"');
        if (text.Length < 3 || text[1] != ':' || (text[2] != '\\' && text[2] != '/')) return null;

        try
        {
            string path = Path.GetFullPath(text);
            if (string.Equals(Path.GetFileName(path), "Vector.exe", StringComparison.OrdinalIgnoreCase))
                path = Path.GetDirectoryName(path);
            return File.Exists(Path.Combine(path, "Vector.exe")) && File.Exists(Path.Combine(path, "Vector.s86"))
                ? DisplayPath(path) : null;
        }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
        catch (PathTooLongException) { return null; }
    }

    private static string DisplayPath(string path)
    {
        string root = Path.GetPathRoot(path);
        string result = root.ToUpperInvariant();
        foreach (string part in path.Substring(root.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string name = part;
            foreach (string entry in Directory.EnumerateDirectories(result, part))
            {
                if (!string.Equals(Path.GetFileName(entry), part, StringComparison.OrdinalIgnoreCase)) continue;
                name = Path.GetFileName(entry);
                break;
            }
            result = Path.Combine(result, name);
        }
        return result;
    }

    internal static string FindSteam(Func<string, bool> supported)
    {
        var roots = new[]
        {
            ReadRegistry(RegistryHive.CurrentUser, RegistryView.Default, "SteamPath"),
            ReadRegistry(RegistryHive.CurrentUser, RegistryView.Default, "InstallPath"),
            ReadRegistry(RegistryHive.LocalMachine, RegistryView.Registry32, "InstallPath"),
            ReadRegistry(RegistryHive.LocalMachine, RegistryView.Registry64, "InstallPath"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam")
        };
        return FindSteam(roots, supported);
    }

    internal static string FindSteam(IEnumerable<string> roots, Func<string, bool> supported)
    {
        var libraries = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in roots)
        {
            if (!Directory.Exists(root)) continue;
            AddLibrary(root, libraries, seen);
            foreach (string folder in new[] { "steamapps", "config" })
            {
                string libraryList = ReadFile(Path.Combine(root, folder, "libraryfolders.vdf"));
                foreach (Match entry in LibraryEntry.Matches(libraryList ?? ""))
                    AddLibrary(Unescape(entry), libraries, seen);
            }
        }

        foreach (string library in libraries)
        {
            string steamapps = Path.Combine(library, "steamapps");
            string manifest = ReadFile(Path.Combine(steamapps, "appmanifest_248970.acf"));
            if (manifest == null) continue;
            var ids = AppId.Matches(manifest);
            var directories = InstallDirectory.Matches(manifest);
            if (ids.Count != 1 || Unescape(ids[0]) != "248970" || directories.Count != 1) continue;
            string directory = Unescape(directories[0]);
            if (string.IsNullOrEmpty(directory) || directory != directory.TrimEnd(' ', '.')
                || directory.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
            string game = Resolve(Path.Combine(steamapps, "common", directory));
            if (game != null && supported(game)) return game;
        }
        return null;
    }

    private static void AddLibrary(string path, List<string> libraries, HashSet<string> seen)
    {
        if (path.Length >= 3 && path[1] == ':' && (path[2] == '\\' || path[2] == '/')
            && Directory.Exists(path) && seen.Add(path)) libraries.Add(path);
    }

    private static string Unescape(Match entry)
    {
        return Regex.Replace(entry.Groups["value"].Value, @"\\([""\\])", "$1");
    }

    private static string ReadFile(string path)
    {
        try { return File.Exists(path) && new FileInfo(path).Length <= 4194304 ? File.ReadAllText(path) : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static string ReadRegistry(RegistryHive hive, RegistryView view, string value)
    {
        try
        {
            using (var root = RegistryKey.OpenBaseKey(hive, view))
            using (var key = root.OpenSubKey(SteamRegistryKey))
                return key == null ? null : key.GetValue(value) as string;
        }
        catch (SecurityException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (IOException) { return null; }
    }
}