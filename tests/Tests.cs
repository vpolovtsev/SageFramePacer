// SageFramePacer, 2026. GPL-3.0-or-later.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using SageFramePacer;

internal static class Tests
{
    static int assertions;

    static void Check(bool test, string message)
    {
        assertions++;
        if (!test) throw new Exception(message);
    }

    static void Throws<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { assertions++; return; }
        throw new Exception(message);
    }

    static void Rates()
    {
        foreach (string value in new[] { "", null, "29", "-1", "59.9", "+60", "1e2", "1001", "9999999999999", "unlim", "0x90" })
            Throws<ArgumentException>(() => FrameRate.Parse(value), "accepted invalid rate " + value);
        foreach (string value in new[] { "Unlimited", " unlimited ", "0", "UNLIMITED" })
            Check(FrameRate.Parse(value) == 0, "unlimited alias");
        for (int fps = FrameRate.Min; fps <= FrameRate.Max; ++fps)
            Check(FrameRate.Parse(FrameRate.Format(fps)) == fps, "cap round trip");
    }

    static void Clocks()
    {
        const long freq = 10000019L;
        var unlocked = new FrameSchedule(FrameRate.Unlimited, freq);
        unlocked.Advance(freq);
        Check(unlocked.Deadline == 0, "unlimited scheduled a wait");
        for (int fps = 30; fps <= 1000; ++fps)
        {
            var timer = new FrameSchedule(fps, freq);
            long now = freq;
            for (int i = 1; i <= fps; i++)
            {
                timer.Advance(now);
                now = timer.Deadline;
                Check(now == freq + (long)i * freq / fps, "deadline drift");
            }
            timer.Advance(now + freq);
            Check(timer.Deadline == now + freq + freq / fps, "missed deadline causes burst");
        }
        var art = new ArtClock();
        art.Update(33);
        Check(art.Frame == 0 && art.Ceiling == 1, "early animation step");
        art.Update(34);
        Check(art.Frame == 1 && art.Changed, "missing animation step");
        art.Update(34);
        Check(!art.Changed, "paused animation advanced");
        art.Update(10000000);
        Check(art.Frame == 300000 && art.Ceiling == 300000, "accumulated art drift");
        art.Update(0);
        Check(art.Changed && art.Frame == 0, "new match did not reset art time");
        foreach (int fps in new[] { 30, 31, 59, 60, 75, 120, 144, 165, 240, 360, 1000, 2579 })
        {
            var meter = new DrawRate(FrameRate.Unlimited, freq);
            var clock = new VisualClock(freq);
            int total = 0;
            double seconds = 0;
            for (int i = 0; i <= fps * 10; ++i)
            {
                clock.Advance(i * freq / fps);
                meter.Observe(freq + i * freq / fps);
                total += clock.Milliseconds;
                seconds += clock.Seconds;
            }
            Check(meter.Rate == fps, "variable draw rate estimate");
            Check(total == 10000 && Math.Abs(seconds - 10) < 1e-8, "visual time tied to frame count");
            clock.Advance(60 * freq);
            Check(clock.Milliseconds == 0, "load interval became a visual step");
            clock.Advance(60 * freq + freq / 6);
            Check(clock.Milliseconds <= 67, "single step too large");
        }
    }

    static void Files(string root)
    {
        var paths = Steam.ParseLibraries(new[] { "\"libraryfolders\"", "  \"path\"  \"D:\\\\Game Library\"", "\"size\"  \"0\"" });
        Check(paths.Single() == @"D:\Game Library", "Steam library path");
        foreach (Game game in Game.All)
        {
            string folder = Path.Combine(root, "steamapps", "common", game.Folder);
            string exe = Path.Combine(folder, game.RelativeExe);
            string dir = Path.GetDirectoryName(exe);
            Directory.CreateDirectory(dir);
            var app = new Installation(game, folder);
            File.WriteAllText(exe, "fixture only");
            Check(Steam.Find(game, new[] { root }) == folder, "Steam discovery: " + game.Id);
            Throws<InvalidDataException>(() => app.Apply(144, true), "modified exe accepted");
            Check(Directory.GetFiles(dir).Length == 1, "wrote to unsupported build");
            string adapter = Path.Combine(dir, game.Adapter);
            string module = Path.Combine(dir, Game.Module);
            string config = Path.Combine(dir, Game.Settings);
            File.WriteAllText(adapter, "another mod");
            Check(!app.Inspect().CanApply, "existing adapter not detected");
            Throws<IOException>(() => app.Restore(), "foreign file was removed");
            Check(File.ReadAllText(adapter) == "another mod", "foreign file changed");
            File.WriteAllText(config, "FPS=60");
            Throws<IOException>(() => app.Restore(), "foreign ini was removed");
            File.WriteAllText(module, "ours");
            File.WriteAllLines(config, new[] { "; SageFramePacer 1", "Game=" + game.Id,
                "FPS=Unlimited", "Stats=1", "RuntimeSHA256=" + Game.Hash(File.ReadAllBytes(module)),
                "AdapterSHA256=" + Game.Hash(File.ReadAllBytes(adapter)) });
            Check(app.Inspect().Installed && app.Inspect().Stats && app.Inspect().Cap == 0, "reading installed settings");
            string ini = File.ReadAllText(config);
            foreach (string cap in new[] { "30", "73", "144", "1000", "Unlimited" })
            {
                byte[] settings = Encoding.ASCII.GetBytes(ini.Replace("FPS=Unlimited", "FPS=" + cap));
                Installation.PublishSettings(config, settings);
                Check(!app.Inspect().NeedsRepair, "valid settings requested repair");
                var loaded = Options.Read(config);
                Check(loaded.Game == game && loaded.Stats && loaded.Cap == FrameRate.Parse(cap), "wrong live update");
                Check(File.ReadAllText(module) == "ours" && File.ReadAllText(adapter) == "another mod", "DLL rewritten");
            }
            Check(Directory.GetFiles(dir).Length == 4, "extra settings files");
            Throws<IOException>(() => Installation.PublishSettings(config + ".missing", new byte[0]), "missing destination");
            Check(Directory.GetFiles(dir).Length == 4, "leaked temporary settings");
            File.WriteAllText(config, "wrong header");
            Throws<InvalidDataException>(() => Options.Read(config), "invalid header");
            File.WriteAllText(config, new string('x', 4097));
            Throws<InvalidDataException>(() => Options.Read(config), "oversized file");
            File.WriteAllText(config, ini.Replace("FPS=Unlimited", "FPS=7"));
            Throws<ArgumentException>(() => Options.Read(config), "invalid live setting");
            Check(app.Inspect().NeedsRepair, "invalid cap reported as active");
            File.WriteAllText(config, ini);
            File.Delete(module);
            Check(app.Inspect().NeedsRepair && app.Inspect().CanApply, "missing module not repairable");
            File.WriteAllText(module, "ours");
            File.WriteAllText(adapter, "changed");
            Throws<IOException>(() => app.Restore(), "changed DLL was removed");
            File.WriteAllText(adapter, "another mod");
            app.Restore();
            app.Restore();
            Check(Directory.GetFiles(dir).Single() == exe, "restore changed stock file");
        }

        string first = Path.Combine(root, "first.bin"), last = Path.Combine(root, "last.bin");
        File.WriteAllText(first, "original");
        Directory.CreateDirectory(last);
        var payload = new[] { new byte[] { 1 }, new byte[] { 2 } };
        Throws<IOException>(() => Installation.Replace(new[] { first, last }, payload), "expected staged rename failure");
        Check(File.ReadAllText(first) == "original" && Directory.GetFiles(root).Length == 1, "rollback incomplete");
        Directory.Delete(last);
        File.SetAttributes(first, FileAttributes.ReadOnly);
        try
        {
            Throws<IOException>(() => Installation.Replace(new[] { first, last }, null), "removed read-only file");
            Check(File.ReadAllText(first) == "original", "read-only file moved");
        }
        finally { File.SetAttributes(first, FileAttributes.Normal); }
        string held = Path.Combine(root, "temporary.old");
        File.WriteAllText(held, "test backup");
        using (var handle = File.Open(held, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var timer = new Timer(_ => handle.Dispose(), null, 150, Timeout.Infinite))
            Installation.DeleteBackup(held);
        Check(!File.Exists(held), "temporary sharing violation left backup behind");
        Installation.Replace(new[] { first, last }, payload);
        Check(File.ReadAllBytes(first).Single() == 1 && File.ReadAllBytes(last).Single() == 2, "new files not committed");
        Throws<ArgumentException>(() => Manager.Run(new[] { "--game", "ra3", "--fps", "144", "--remove" },
                                                TextWriter.Null), "conflicting command accepted");
    }

    // Optional. Only read the user's Steam folders. Exercise real manager
    // resources on a private, disposable copy of each supported executable.
    static void SteamCopies(string temp)
    {
        string[] libraries = Steam.Libraries();
        int seen = 0;
        foreach (Game game in Game.All)
        {
            string original = Steam.Find(game, libraries);
            if (original == "") continue;
            new Installation(game, original).Verify();
            string folder = Path.Combine(temp, "Steam copies", game.Folder);
            string exe = Path.Combine(folder, game.RelativeExe);
            string dir = Path.GetDirectoryName(exe);
            Directory.CreateDirectory(dir);
            File.Copy(Path.Combine(original, game.RelativeExe), exe);
            File.SetAttributes(exe, FileAttributes.Normal);
            var app = new Installation(game, folder);
            string[] target = { "--dir", folder, "--game", game.Id };
            Action<string[]> run = args => Check(Manager.Run(target.Concat(args).ToArray(), TextWriter.Null) == 0, "CLI error");
            run(new[] { "--verify" });
            run(new[] { "--fps", "144", "--stats" });
            Check(app.Inspect().Installed && !app.Inspect().NeedsRepair && app.Inspect().Stats, "install failed");
            string module = Path.Combine(dir, Game.Module);
            string adapter = Path.Combine(dir, game.Adapter);
            string ini = Path.Combine(dir, Game.Settings);
            using (var hold = File.Open(module, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                run(new[] { "--fps", "73" });
                Check(Options.Read(ini).Cap == 73 && !Options.Read(ini).Stats, "live edit failed");
                run(new[] { "--fps", "Unlimited" });
                Check(Options.Read(ini).Cap == FrameRate.Unlimited, "unlimited failed");
            }
            File.Delete(adapter);
            Throws<InvalidDataException>(() => run(new[] { "--verify" }), "incomplete install verified");
            run(new[] { "--fps", "60" });
            run(new[] { "--verify" });
            Check(File.Exists(adapter) && app.Inspect().Cap == 60, "repair failed");
            File.WriteAllText(Path.Combine(dir, Game.Log), "fixture");
            File.WriteAllText(Path.Combine(dir, Game.Metrics), "fixture");
            run(new[] { "--remove" });
            run(new[] { "--remove" });
            Check(Directory.GetFiles(dir).Single() == exe, "uninstall left files");
            app.Verify();
            Console.WriteLine("Steam copy passed for {0} {1}", game.Title, game.Version);
            ++seen;
        }
        Check(seen != 0, "No supported games in Steam libraries.");
    }

    static int Main(string[] args)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "SageFramePacer-" + Guid.NewGuid().ToString("N")));
        try
        {
            Rates();
            Clocks();
            Files(root.FullName);
            if (args.Length == 1 && args[0] == "--steam") SteamCopies(root.FullName);
            else if (args.Length != 0) throw new ArgumentException("Use Tests.exe [--steam].");
            Console.WriteLine("{0} checks passed.", assertions);
            return 0;
        }
        finally { root.Delete(true); }
    }
}
