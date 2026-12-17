using System;
using System.IO;
using System.Text;

internal static class SteamTests
{
    private static void Require(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private static string Escape(string path)
    {
        return path.Replace("\\", "\\\\");
    }

    private static void Manifest(string library, string id, string folder)
    {
        string path = Path.Combine(library, @"steamapps\appmanifest_248970.acf");
        File.WriteAllText(path, "\"AppState\"\n{\n\t\"appid\" \"" + id + "\"\n\t\"installdir\" \"" +
            Escape(folder) + "\"\n}\n", Encoding.UTF8);
    }

    private static int Main(string[] args)
    {
        string fixture = Path.GetFullPath(args[0]);
        string primary = Path.Combine(fixture, "Steam");
        string secondary = Path.Combine(fixture, "Library \u0418\u0433\u0440\u044b");
        string game = Path.Combine(secondary, @"steamapps\common\Renamed Vector");
        string wrong = Path.Combine(primary, @"steamapps\common\Vector");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(wrong);
        foreach (string file in new[] { "Vector.exe", "Vector.s86" })
        {
            File.Copy(Path.Combine(args[1], file), Path.Combine(game, file));
            File.WriteAllText(Path.Combine(wrong, file), "unsupported");
        }
        Func<string, bool> supported = folder => Launcher.Supported(args[2], folder);
        Func<string> detect = () => GameFolder.FindSteam(new[] { "", primary, primary }, supported);
        Require(GameFolder.Resolve("\"" + Path.Combine(game, "Vector.exe") + "\"") == game, "Quoted executable");
        Require(GameFolder.Resolve(game.ToLowerInvariant()) == game, "Restore drive and folder display casing");
        Require(supported(game) && !supported(wrong), "Platform game verification");
        File.Copy(Path.Combine(game, "Vector.exe"), Path.Combine(wrong, "Vector.exe"), true);
        Require(!supported(wrong), "Mismatched secondary image");
        string list = Path.Combine(primary, @"steamapps\libraryfolders.vdf");
        File.WriteAllText(list, "\"libraryfolders\"\n{\n\"0\"\n{\n\"path\" \"" + Escape(primary) +
            "\"\n}\n\"1\"\n{\n\"path\" \"" + Escape(secondary) + "\"\n}\n}");
        Manifest(primary, "248970", "Vector");
        Require(detect() == null, "Unsupported primary library");
        Manifest(secondary, "248971", "Renamed Vector");
        Require(detect() == null, "Wrong app ID");
        Manifest(secondary, "248970", @"..\common\Renamed Vector");
        Require(detect() == null, "Traversal");
        Manifest(secondary, "248970", "Renamed Vector");
        Require(detect() == game, "Modern secondary library after unsupported primary");
        File.Delete(list);
        Directory.CreateDirectory(Path.Combine(primary, "config"));
        File.WriteAllText(Path.Combine(primary, @"config\libraryfolders.vdf"), "\"2\"\t\"" + Escape(secondary) + "\"");
        Require(detect() == game, "Legacy secondary library");
        File.Delete(Path.Combine(secondary, @"steamapps\appmanifest_248970.acf"));
        File.Delete(Path.Combine(primary, @"steamapps\appmanifest_248970.acf"));
        File.Copy(Path.Combine(game, "Vector.s86"), Path.Combine(wrong, "Vector.s86"), true);
        Require(detect() == null, "Folder name cannot replace manifest");
        Console.WriteLine("Steam discovery and image validation passed.");
        return 0;
    }
}