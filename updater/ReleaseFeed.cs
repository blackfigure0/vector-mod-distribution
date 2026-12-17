using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

internal sealed class ReleaseFeed
{
    internal sealed class Offer
    {
        internal Version Version;
        internal long Length;
        internal string Digest;
        internal string Build;
        internal bool NeedsSetup;
    }

    private readonly string origin;
    private readonly byte[] modulus;
    internal ReleaseFeed(string origin, byte[] modulus)
    {
        this.origin = origin;
        this.modulus = modulus;
    }

    internal static ReleaseFeed Installed()
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("trust.txt"))
        {
            if (stream == null) return null;
            using (var reader = new StreamReader(stream))
                return new ReleaseFeed(reader.ReadLine(), Convert.FromBase64String(reader.ReadLine()));
        }
    }

    internal Offer Verify(byte[] descriptor)
    {
        int split = Array.IndexOf(descriptor, (byte)10);
        if (split < 1 || descriptor.Length > 4096) throw new InvalidDataException("Invalid update descriptor.");
        byte[] signature = Convert.FromBase64String(Encoding.ASCII.GetString(descriptor, 0, split));
        byte[] body = new byte[descriptor.Length - split - 1];
        Array.Copy(descriptor, split + 1, body, 0, body.Length);
        using (var rsa = new RSACryptoServiceProvider(new CspParameters(24) { Flags = CspProviderFlags.CreateEphemeralKey }))
        {
            rsa.ImportParameters(new RSAParameters { Modulus = modulus, Exponent = new byte[] { 1, 0, 1 } });
            if (!rsa.VerifyData(body, CryptoConfig.MapNameToOID("SHA256"), signature))
                throw new InvalidDataException("Update signature rejected.");
        }
        var fields = Encoding.ASCII.GetString(body).Split('\n');
        if (fields.Length != 6 || fields[0] != "vector-stable-v1" ||
            !Regex.IsMatch(fields[1], @"\A[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z") ||
            !Regex.IsMatch(fields[2], @"\A[1-9][0-9]{0,8}\z") ||
            !Regex.IsMatch(fields[3], @"\A[a-f0-9]{64}\z") || !Regex.IsMatch(fields[4], @"\A[a-f0-9]{64}\z") ||
            !Regex.IsMatch(fields[5], @"\A[1-9][0-9]{0,4}\z"))
            throw new InvalidDataException("Invalid release metadata.");
        var version = Version.Parse(fields[1]);
        if (version.ToString() != fields[1] || long.Parse(fields[2]) > 268435456)
            throw new InvalidDataException("Invalid release size or version.");
        return new Offer { Version = version, Length = long.Parse(fields[2]), Digest = fields[3],
            Build = fields[4], NeedsSetup = fields[5] != "1" };
    }

    private void Fetch(string asset, string tag, Stream output, long limit, Action<long> progress, CancellationToken token)
    {
        if (origin == "local")
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-feed", asset);
            using (var input = File.OpenRead(path)) Copy(input, output, limit, progress, token);
            return;
        }
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        var uri = new Uri(origin + "/releases/" + tag + "/" + asset);
        for (int attempt = 0; attempt < 5; ++attempt)
        {
            token.ThrowIfCancellationRequested();
            if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                (uri.Host != "github.com" && uri.Host != "release-assets.githubusercontent.com" &&
                 uri.Host != "objects.githubusercontent.com"))
                throw new InvalidDataException("Untrusted update redirect.");
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.UserAgent = "VectorMultiplayer/1";
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = 10000;
            using (token.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400)
                {
                    uri = new Uri(uri, response.Headers["Location"]);
                    continue;
                }
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > limit)
                    throw new InvalidDataException("Invalid update response.");
                using (var input = response.GetResponseStream()) Copy(input, output, limit, progress, token);
                return;
            }
        }
        throw new InvalidDataException("Too many redirects.");
    }

    private static long Copy(Stream input, Stream output, long limit, Action<long> progress, CancellationToken token)
    {
        var buffer = new byte[65536];
        long count = 0;
        var timer = Stopwatch.StartNew();
        for (;;)
        {
            token.ThrowIfCancellationRequested();
            int size = input.Read(buffer, 0, buffer.Length);
            if (size == 0) return count;
            count += size;
            if (count > limit || timer.Elapsed.TotalMinutes > 10) throw new InvalidDataException("Transfer exceeded limits.");
            output.Write(buffer, 0, size);
            if (progress != null) progress(count);
        }
    }

    internal static bool IsNewer(Version offered, Version installed, Version highest)
    {
        return offered > installed && offered >= highest;
    }

    internal Offer Check(CancellationToken token)
    {
        using (var stream = new MemoryStream())
        {
            Fetch("update.v1", "latest/download", stream, 4096, null, token);
            return Verify(stream.ToArray());
        }
    }

    internal void Download(Offer offer, string path, string stage, Action<long> progress, CancellationToken token)
    {
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            Fetch("Vector-" + offer.Version + ".zip", "download/v" + offer.Version, file, offer.Length, progress, token);
            file.Position = 0;
            using (var sha = SHA256.Create())
                if (file.Length != offer.Length ||
                    BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant() != offer.Digest)
                    throw new InvalidDataException("Update digest mismatch.");
            file.Position = 0;
            Extract(file, stage, token);
        }
        var release = Metadata(Path.Combine(stage, "release.json"));
        var online = Metadata(Path.Combine(stage, "mods/vector.multiplayer/resources/online-contract.json"));
        if ((string)release["version"] != offer.Version.ToString() || (string)online["build"] != offer.Build ||
            (string)online["product"] != offer.Version.ToString()) throw new InvalidDataException("Wrong release identity.");
        var packages = (Dictionary<string, object>)release["packages"];
        if (packages.Count != 4) throw new InvalidDataException("Wrong package count.");
        foreach (var id in new[] { "vector.multiplayer", "vector.appearance", "vector.controls", "vector.tweaks" })
        {
            var module = Metadata(Path.Combine(stage, "mods", id, "mod.json"));
            if ((string)module["id"] != id || (string)module["version"] != (string)packages[id] ||
                !File.Exists(Path.Combine(stage, "mods", id, "bin", "mod.dll")))
                throw new InvalidDataException("Wrong module identity.");
        }
    }

    internal static Dictionary<string, object> Metadata(string path)
    {
        if (new FileInfo(path).Length > 1048576) throw new InvalidDataException("Invalid metadata size.");
        return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
    }

    internal static void Extract(Stream source, string stage, CancellationToken token)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string prefix = Path.GetFullPath(stage) + "\\";
        using (var archive = new ZipArchive(source, ZipArchiveMode.Read, true))
        {
            long remaining = 536870912;
            foreach (var entry in archive.Entries)
            {
                string name = entry.FullName;
                if (files.Count >= 4096 || name.Length > 190 || entry.Length > remaining || !files.Add(name) ||
                    !Regex.IsMatch(name, @"\A(?:payload\.sha256|release\.json|(?:licenses|bin|mods/vector\.(?:appearance|multiplayer|controls|tweaks))/[a-zA-Z0-9_./-]+)\z"))
                    throw new InvalidDataException("Unexpected update entry.");
                foreach (string part in name.Split('/'))
                    if (part.Length == 0 || part.EndsWith(".") ||
                        Regex.IsMatch(part, @"(?i)^(con|prn|aux|nul|com[0-9]|lpt[0-9])(\.|$)"))
                        throw new InvalidDataException("Invalid update path.");
                string file = Path.GetFullPath(Path.Combine(prefix, name));
                if (!file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Invalid update path.");
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                using (var input = entry.Open())
                using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    if (Copy(input, output, entry.Length, null, token) != entry.Length)
                        throw new InvalidDataException("Truncated update.");
                remaining -= entry.Length;
            }
        }
        foreach (var required in new[] { "bin/vmod.exe", "bin/vector-adapter.dll", "bin/appearance-prepare-preview.exe",
            "release.json", "mods/vector.multiplayer/resources/worker/vector-multiplayer-worker.exe" })
            if (!files.Contains(required)) throw new InvalidDataException("Missing release files.");
        if (!files.Remove("payload.sha256")) throw new InvalidDataException("Missing inventory.");
        foreach (var line in File.ReadAllLines(Path.Combine(stage, "payload.sha256")))
            if (line.Length < 67 || !files.Remove(line.Substring(66))) throw new InvalidDataException("Unexpected inventory.");
        if (files.Count != 0) throw new InvalidDataException("Unlisted files.");
    }
}