using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal static partial class Launcher
{
    private static void ReplaceText(string path, string value)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N");
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var bytes = Encoding.ASCII.GetBytes(value);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(true);
        }
        if (File.Exists(path)) File.Replace(temporary, path, null);
        else File.Move(temporary, path);
    }

    private static string Other(string slot) { return slot == "A" ? "B" : "A"; }

    private static Version InstalledVersion(string release)
    {
        return Version.Parse((string)ReleaseFeed.Metadata(Path.Combine(release, "release.json"))["version"]);
    }

    private static string Recover(string data, bool interactive)
    {
        string marker = Path.Combine(Root, "active.txt");
        string slot = File.ReadAllText(marker);
        if (slot != "A" && slot != "B") throw new IOException(Repair);
        string pending = Path.Combine(data, "first-start.txt");
        if (interactive && File.Exists(pending))
        {
            string previous = File.ReadAllText(pending);
            if (previous != "A" && previous != "B") throw new IOException(Repair);
            ValidatePayload(Path.Combine(Root, previous));
            ReplaceText(marker, previous);
            File.Delete(pending);
            File.WriteAllText(Path.Combine(data, "update-error.log"), "Interrupted first startup. Restored " + previous);
            return previous;
        }
        return slot;
    }

    private static void RunInstalled(string slot, string data, string game)
    {
        var feed = ReleaseFeed.Installed();
        string marker = Path.Combine(Root, "active.txt");
        string pending = Path.Combine(data, "first-start.txt");
        string errorLog = Path.Combine(data, "update-error.log");
        bool trial = false;
        bool restored = false;
        for (;;)
        {
            string release = Path.Combine(Root, slot);
            try
            {
                using (var updates = new UpdateSession(feed, release, data, game, trial, restored))
                {
                    Play(release, data, game, updates);
                    if (File.Exists(pending)) throw new IOException("The new release did not reach the main menu.");
                    if (!updates.Restart) return;
                    string target = Other(slot);
                    ValidatePayload(Path.Combine(Root, target));
                    ReplaceText(Path.Combine(data, "highest.txt"), updates.Version.ToString());
                    ReplaceText(pending, slot);
                    ReplaceText(marker, target);
                    slot = target;
                    trial = true;
                    restored = false;
                }
            }
            catch (Exception error)
            {
                if (!trial || !File.Exists(pending)) throw;
                slot = Recover(data, true);
                File.WriteAllText(errorLog, error.Message);
                restored = true;
                trial = false;
            }
        }
    }

    private sealed class UpdateSession : IDisposable
    {
        private const int Phase = 4, Command = 8, Menu = 12, Ready = 16, Interrupted = 20;
        private const int Available = 1, Transfer = 2, Preparing = 13, Confirm = 14, Failed = 15,
            Closing = 16, Setup = 17, Restored = 18;
        private readonly string channel = @"Local\VectorUpdate-" + Guid.NewGuid().ToString("N");
        private readonly MemoryMappedFile mapping;
        private readonly MemoryMappedViewAccessor view;
        private readonly ReleaseFeed feed;
        private readonly string data, game, release;
        private readonly bool trial, restored;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private CancellationTokenSource transfer;
        private Task download;
        private bool staged;
        private ReleaseFeed.Offer offer;
        internal bool Restart { get; private set; }
        internal Version Version { get { return offer.Version; } }

        internal UpdateSession(ReleaseFeed feed, string release, string data, string game, bool trial, bool restored)
        {
            this.feed = feed;
            this.data = data;
            this.release = release;
            this.game = game;
            this.trial = trial;
            this.restored = restored;
            if (feed == null) return;
            mapping = MemoryMappedFile.CreateNew(channel, 24);
            view = mapping.CreateViewAccessor();
            view.Write(0, 1);
        }

        internal void Configure(ProcessStartInfo start)
        {
            start.EnvironmentVariables.Remove("VECTOR_UPDATE_CHANNEL");
            if (feed != null) start.EnvironmentVariables["VECTOR_UPDATE_CHANNEL"] = channel;
        }

        private void Prepare(CancellationToken token, Action<string> write)
        {
            string temp = Path.Combine(Root, "stage-" + Guid.NewGuid().ToString("N"));
            string zip = temp + ".zip";
            string target = Path.Combine(Root, Other(Path.GetFileName(release)));
            Directory.CreateDirectory(temp);
            try
            {
                feed.Download(offer, zip, temp, n => view.Write(Phase, Transfer + (int)(10 * n / offer.Length)), token);
                token.ThrowIfCancellationRequested();
                view.Write(Phase, Preparing);
                ValidatePayload(temp);
                if (Run(temp, System.Reflection.Assembly.GetExecutingAssembly().Location,
                    "--prepare " + Quote(temp) + " " + Quote(game), write) != 0)
                    throw new IOException("Candidate content preparation failed.");
                token.ThrowIfCancellationRequested();
                if (Directory.Exists(target))
                {
                    Inspect(target);
                    if (File.Exists(Path.Combine(target, "payload.sha256")))
                        CleanPayload(target);
                    if (Directory.Exists(target)) Directory.Delete(target);
                }
                Directory.Move(temp, target);
            }
            finally
            {
                if (File.Exists(zip)) File.Delete(zip);
                if (Directory.Exists(temp)) Directory.Delete(temp, true);
            }
        }

        private ReleaseFeed.Offer Check()
        {
            var candidate = feed.Check(lifetime.Token);
            var installed = InstalledVersion(release);
            string highest = Path.Combine(data, "highest.txt");
            var floor = File.Exists(highest) ? System.Version.Parse(File.ReadAllText(highest)) : installed;
            if (!ReleaseFeed.IsNewer(candidate.Version, installed, floor)) return null;
            return candidate;
        }

        internal void Monitor(Process process, Action<string> write)
        {
            if (feed == null) return;
            try { Watch(process, write); }
            catch
            {
                if (!process.HasExited) { process.Kill(); process.WaitForExit(); }
                throw;
            }
        }

        private void Watch(Process process, Action<string> write)
        {
            var clock = Stopwatch.StartNew();
            bool started = false;
            Task<ReleaseFeed.Offer> check = null;
            long nextCheck = 0;
            int retry = 30;
            while (!process.WaitForExit(75))
            {
                if (!started)
                {
                    int ready = view.ReadInt32(Ready);
                    if (trial && (ready < 0 || clock.Elapsed.TotalSeconds > 90))
                        throw new IOException("Update failed its startup check.");
                    if (ready != 1) continue;
                    if (trial) File.Delete(Path.Combine(data, "first-start.txt"));
                    started = true;
                    write("Managed release ready " + InstalledVersion(release));
                    if (restored) view.Write(Phase, Restored);
                }
                int command = view.ReadInt32(Command);
                if (command != 0) view.Write(Command, 0);
                if (command == 2 && staged)
                {
                    Restart = process.WaitForExit(10000);
                    if (Restart) return;
                    view.Write(Phase, Confirm);
                    continue;
                }
                if (command == 1 && download != null && view.ReadInt32(Phase) <= 12) transfer.Cancel();
                if (download != null)
                {
                    if (!download.IsCompleted) continue;
                    try
                    {
                        download.GetAwaiter().GetResult();
                        transfer.Token.ThrowIfCancellationRequested();
                        staged = true;
                        view.Write(Phase, view.ReadInt32(Menu) == 1 && view.ReadInt32(Interrupted) == 0 ? Closing : Confirm);
                    }
                    catch (Exception error)
                    {
                        write("Update stopped. " + error.Message);
                        view.Write(Phase, transfer.IsCancellationRequested ? Available : Failed);
                    }
                    transfer.Dispose();
                    transfer = null;
                    download = null;
                    continue;
                }
                if (command == 1 && staged) { view.Write(Phase, Closing); continue; }
                if (command == 1 && offer != null && !offer.NeedsSetup)
                {
                    view.Write(Interrupted, 0);
                    view.Write(Phase, Transfer);
                    transfer = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    download = Task.Run(() => Prepare(transfer.Token, write));
                    continue;
                }
                if (offer != null || restored) continue;
                if (check == null && clock.ElapsedMilliseconds >= nextCheck)
                    check = Task.Run(() => Check());
                if (check == null || !check.IsCompleted) continue;
                try
                {
                    offer = check.GetAwaiter().GetResult();
                    if (offer != null)
                    {
                        view.Write(Phase, offer.NeedsSetup ? Setup : Available);
                        write("Verified update " + offer.Version);
                    }
                    retry = 30;
                    nextCheck = clock.ElapsedMilliseconds + 900000;
                }
                catch (Exception error)
                {
                    write("Update check skipped. " + error.Message);
                    nextCheck = clock.ElapsedMilliseconds + retry * 1000;
                    retry = Math.Min(900, retry * 2);
                }
                check = null;
            }
            if (staged && view.ReadInt32(Command) == 2) Restart = true;
        }

        public void Dispose()
        {
            lifetime.Cancel();
            if (download != null)
            {
                try { download.GetAwaiter().GetResult(); }
                catch (Exception error) { Debug.WriteLine(error.Message); }
            }
            if (transfer != null) transfer.Dispose();
            lifetime.Dispose();
            if (view != null) view.Dispose();
            if (mapping != null) mapping.Dispose();
        }
    }
}