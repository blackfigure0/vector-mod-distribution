using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("Vector Multiplayer")]
[assembly: AssemblyProduct("Vector Multiplayer")]
[assembly: AssemblyCopyright("Copyright (c) 2026 blackfigure0")]

internal static partial class Launcher
{
    private static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    private const string Profile = " --profile multiplayer";
    private const string Repair = "Run Vector Multiplayer Setup again to repair this installation.";
    private const string Unsupported = "Select the original Steam Vector.exe. Verify the game files in Steam if this build is unsupported.";

    [STAThread]
    private static int Main(string[] args)
    {
        bool interactive = args.Length == 0 || (args.Length == 1 && args[0] == "--choose");
        try
        {
            if (args.Length == 2 && args[0] == "--inspect")
            {
                Inspect(args[1]);
                return 0;
            }
            if (args.Length == 3 && args[0] == "--destination")
            {
                ValidateDestination(args[1], args[2]);
                return 0;
            }
            if (args.Length == 2 && args[0] == "--detect")
            {
                string game = FindGame(Root, args[1]);
                if (game == null) return 2;
                File.WriteAllBytes(Path.Combine(Root, "detected.txt"), Encoding.Unicode.GetBytes(game));
                return 0;
            }
            if (args.Length == 2 && args[0] == "--validate")
                return Supported(Root, GameFolder.Resolve(args[1])) ? 0 : 2;
            if (args.Length == 2 && args[0] == "--clean-payload")
            {
                CleanPayload(args[1]);
                return 0;
            }
            if (args.Length == 3 && args[0] == "--prepare")
            {
                ValidatePayload(args[1]);
                string game = GameFolder.Resolve(args[2]);
                if (!Supported(args[1], game)) throw new IOException(Unsupported);
                string resources = Path.Combine(args[1], @"mods\vector.multiplayer\resources");
                string prepare = Path.Combine(resources, "prepare");
                if (Run(args[1], Path.Combine(prepare, @"runtime\python.exe"),
                    "-B " + Quote(Path.Combine(prepare, @"tools\prepare_local_content.py")) +
                    " --game " + Quote(game) + " --output " + Quote(resources), Console.Error.WriteLine) != 0)
                    throw new IOException("Cannot prepare multiplayer data. Verify Vector in Steam.");
                string checksums = Path.Combine(args[1], "payload.sha256");
                var entries = new List<string>(File.ReadAllLines(checksums));
                foreach (string entry in File.ReadAllLines(Path.Combine(prepare, "expected.sha256")))
                    if (!entries.Contains(entry)) entries.Add(entry);
                File.WriteAllLines(checksums, entries.ToArray());
                ValidatePayload(args[1]);
                string preview = Path.Combine(args[1], @"mods\vector.appearance\resources\preview.bin");
                if (Run(args[1], "appearance-prepare-preview.exe",
                    "--game " + Quote(game) + " --output " + Quote(preview), Console.Error.WriteLine) != 0)
                    throw new IOException("Cannot generate the Store preview. Verify Vector in Steam.");
                return 0;
            }
            if (!interactive && (args.Length != 1 || args[0] != "--verify"))
                throw new ArgumentException("Expected --verify or --choose.");
            string data = Path.Combine(Root, "data");
            using (var session = Lock(data))
            {
                string slot = Recover(data, interactive);
                if (slot != "A" && slot != "B") throw new IOException(Repair);
                string release = Path.Combine(Root, slot);
                ValidatePayload(release);
                if (!File.Exists(Path.Combine(release, @"mods\vector.appearance\resources\preview.bin")))
                    throw new IOException(Repair);
                string game = FindGame(release, data);
                if (interactive && (game == null || args.Length > 0))
                {
                    game = Choose(release);
                    if (game == null) return 0;
                }
                if (game == null) throw new IOException(Unsupported);
                if (!interactive) return 0;
                File.WriteAllText(Path.Combine(data, "game.txt"), game, Encoding.Unicode);
                RunInstalled(slot, data, game);
            }
            return 0;
        }
        catch (Exception error)
        {
            if (interactive)
            {
                string message = error.Message == Repair ? Repair : error.Message + "\n\n" + Repair;
                MessageBox.Show(message, "Vector Multiplayer", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            else Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static void Inspect(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The installation contains a link. Choose a regular directory.");
        if (!Directory.Exists(path)) return;
        foreach (string child in Directory.EnumerateFileSystemEntries(path)) Inspect(child);
    }

    private static void CleanPayload(string release)
    {
        release = Path.GetFullPath(release).TrimEnd('\\');
        string slot = Path.GetFileName(release);
        string owner = Path.Combine(Path.GetDirectoryName(release), @"data\owner.txt");
        if ((slot != "A" && slot != "B") || File.ReadAllText(owner) != "Vector Multiplayer 1")
            throw new IOException("Unrecognized product payload.");
        Inspect(release);
        string manifest = Path.Combine(release, "payload.sha256");
        if (new FileInfo(manifest).Length > 1024 * 1024) throw new IOException("Invalid package checksums.");
        string prefix = release + "\\";
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in File.ReadAllLines(manifest))
        {
            if (!Regex.IsMatch(line, @"\A[0-9a-f]{64}  [a-zA-Z0-9_./-]+\z"))
                throw new IOException("Invalid package checksum.");
            string path = Path.GetFullPath(Path.Combine(prefix, line.Substring(66)));
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !files.Add(path))
                throw new IOException("Invalid package path.");
        }
        if (files.Count == 0) throw new IOException("Missing package checksums.");
        files.Add(Path.Combine(release, @"mods\vector.appearance\resources\preview.bin"));
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in files)
        {
            if (File.Exists(file)) File.Delete(file);
            for (string directory = Path.GetDirectoryName(file);
                 directory.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
                 directory = Path.GetDirectoryName(directory)) directories.Add(directory);
        }
        File.Delete(manifest);
        var ordered = new List<string>(directories);
        ordered.Sort((left, right) => right.Length.CompareTo(left.Length));
        foreach (string directory in ordered)
            if (Directory.Exists(directory) && Directory.GetFileSystemEntries(directory).Length == 0)
                Directory.Delete(directory);
    }

    private static void ValidateDestination(string destination, string game)
    {
        string path = Path.GetFullPath(destination).TrimEnd('\\');
        string original = Path.GetFullPath(game).TrimEnd('\\');
        if (path.Length < 3 || path[1] != ':' || path[2] != '\\'
            || path.Equals(original, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(original + "\\", StringComparison.OrdinalIgnoreCase)
            || original.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a separate local folder outside the Vector game directory.");
        for (var parent = new DirectoryInfo(path); parent != null; parent = parent.Parent)
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Choose a regular folder without directory links.");
        if (File.Exists(path)) throw new IOException("The destination is a file.");
        if (!Directory.Exists(path)) return;
        Inspect(path);
        using (var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator())
            if (!entries.MoveNext()) return;
        string owner = Path.Combine(path, @"data\owner.txt");
        if (!File.Exists(owner) || File.ReadAllText(owner) != "Vector Multiplayer 1")
            throw new IOException("Choose an empty folder or an existing Vector Multiplayer installation.");
    }

    private static FileStream Lock(string data)
    {
        try
        {
            return File.Open(Path.Combine(data, "session.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error)
        {
            throw new IOException("Close Vector Multiplayer and Setup, then try again.", error);
        }
    }

    private static void Play(string release, string data, string game, UpdateSession updates)
    {
        string logs = Path.Combine(data, "logs");
        Directory.CreateDirectory(logs);
        string logPath = Path.Combine(logs, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".log");
        using (var log = new StreamWriter(logPath) { AutoFlush = true })
        {
            Action<string> write = line => { lock (log) log.WriteLine(DateTime.UtcNow.ToString("O") + " " + line); };
            string options = "--data " + Quote(data) + " --mods " + Quote(Path.Combine(release, "mods"));
            if (!File.Exists(Path.Combine(data, @"profiles\profile-multiplayer\vector.tweaks.json")) &&
                Run(release, "vmod.exe", options + " settings vector.tweaks" + Profile + " --set fast-loading true", write) != 0)
                throw new IOException("Cannot initialize the multiplayer profile. See " + logPath);
            string arguments = options + " run" + Profile + " --game " + Quote(Path.Combine(game, "Vector.exe"));
            if (Run(release, "vmod.exe", arguments, write, updates) != 0)
                throw new IOException("Vector could not run. See " + logPath);
        }
    }

    private static string Choose(string release)
    {
        using (var dialog = new OpenFileDialog { Title = "Locate the supported Steam copy of Vector.exe", Filter = "Vector|Vector.exe" })
        {
            while (dialog.ShowDialog() == DialogResult.OK)
            {
                string game = GameFolder.Resolve(dialog.FileName);
                if (Supported(release, game)) return game;
                MessageBox.Show(Unsupported, "Vector Multiplayer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return null;
        }
    }

    private static string FindGame(string release, string data)
    {
        string file = Path.Combine(data, "game.txt");
        string game = File.Exists(file) ? GameFolder.Resolve(File.ReadAllText(file)) : null;
        return Supported(release, game) ? game : GameFolder.FindSteam(path => Supported(release, path));
    }

    internal static bool Supported(string release, string game)
    {
        return game != null && Run(release, "vmod.exe", "doctor --game " + Quote(Path.Combine(game, "Vector.exe")),
            Console.Error.WriteLine) == 0;
    }

    private static void ValidatePayload(string release)
    {
        string prefix = Path.GetFullPath(release).TrimEnd('\\') + "\\";
        string[] lines = File.ReadAllLines(Path.Combine(release, "payload.sha256"));
        if (lines.Length == 0) throw new IOException("Missing package checksums.");
        foreach (string line in lines)
        {
            if (line.Length < 67 || line.Substring(64, 2) != "  ") throw new IOException("Invalid package checksum.");
            string path = Path.GetFullPath(Path.Combine(prefix, line.Substring(66)));
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new IOException("Invalid package path.");
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
            {
                string actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                if (actual != line.Substring(0, 64)) throw new IOException("A file changed: " + line.Substring(66));
            }
        }
    }

    private static int Run(string release, string tool, string arguments, Action<string> write, UpdateSession updates = null)
    {
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(release, "bin", tool),
            WorkingDirectory = release,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (updates != null) updates.Configure(start);
        using (Process process = Process.Start(start))
        {
            Task output = Task.Run(() => Forward(process.StandardOutput, write));
            Task errors = Task.Run(() => Forward(process.StandardError, write));
            if (updates != null) updates.Monitor(process, write);
            process.WaitForExit();
            Task.WaitAll(output, errors);
            return process.ExitCode;
        }
    }

    private static void Forward(TextReader stream, Action<string> write)
    {
        string line;
        while ((line = stream.ReadLine()) != null) write(line);
    }

    private static string Quote(string path)
    {
        if (path.Contains("\"")) throw new ArgumentException("Invalid path.");
        return "\"" + path + new string('\\', path.Length - path.TrimEnd('\\').Length) + "\"";
    }
}