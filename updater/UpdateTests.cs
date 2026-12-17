using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

internal static class UpdateTests
{
    private static void Require(bool result)
    {
        if (!result) throw new Exception("Update invariant failed.");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Unsafe update was accepted.");
    }

    private static void Main()
    {
        using (var key = new RSACryptoServiceProvider(3072, new CspParameters(24) { Flags = CspProviderFlags.CreateEphemeralKey }))
        {
            var feed = new ReleaseFeed("local", key.ExportParameters(false).Modulus);
            Func<string, byte[]> sign = body => Encoding.ASCII.GetBytes(Convert.ToBase64String(
                key.SignData(Encoding.ASCII.GetBytes(body), CryptoConfig.MapNameToOID("SHA256"))) + "\n" + body);
            string metadata = "vector-stable-v1\n1.2.3\n123\n" + new string('a', 64) + "\n" + new string('b', 64) + "\n1";
            var descriptor = sign(metadata);
            Require(feed.Verify(descriptor).Version == new Version("1.2.3"));
            descriptor[descriptor.Length - 1] = 50;
            Reject(() => feed.Verify(descriptor));
            Reject(() => feed.Verify(sign(metadata.Replace("\n123\n", "\n300000000\n"))));
            Reject(() => feed.Verify(sign(metadata.Replace("1.2.3", "1.2.3/../../"))));
            Require(!ReleaseFeed.IsNewer(new Version("1.2.3"), new Version("1.2.3"), new Version("1.2.3")));
            Require(!ReleaseFeed.IsNewer(new Version("1.2.3"), new Version("1.2.2"), new Version("1.2.4")));
            Require(ReleaseFeed.IsNewer(new Version("1.2.3"), new Version("1.2.2"), new Version("1.2.3")));
        }
        foreach (var name in new[] { "bin/../../escape", "bin/../file", "bin/NUL.txt", "bin/stream:a", "mods/unexpected/file", "bin/duplicate" })
        {
            using (var stream = new MemoryStream())
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
                {
                    archive.CreateEntry(name);
                    if (name == "bin/duplicate") archive.CreateEntry("bin/DUPLICATE");
                }
                stream.Position = 0;
                var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
                try
                {
                    Reject(() => ReleaseFeed.Extract(stream, directory.FullName, CancellationToken.None));
                    if (name != "bin/duplicate") Require(directory.GetFileSystemInfos().Length == 0);
                }
                finally { directory.Delete(true); }
            }
        }
        Console.WriteLine("PASS signed metadata, tampering, limits, downgrade, retry and unsafe archive paths");
    }
}