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

    static void ZoomSettings()
    {
        foreach (float factor in CameraZoom.Presets)
            Check(CameraZoom.Parse(CameraZoom.Format(factor)) == factor, "zoom round trip");
        Check(CameraZoom.Parse(" 1.50 ") == 1.5f && CameraZoom.Parse("1.0") == CameraZoom.Original, "decimal zoom");
        foreach (string value in new[] { null, "", "0", "-1", "1,5", "1.24999999", "1.6", "2", "1e0", "NaN", "Infinity" })
            Throws<ArgumentException>(() => CameraZoom.Parse(value), "accepted invalid zoom " + value);
        foreach (float value in new[] { 0f, 1.3f, 1.75f, float.NaN, float.PositiveInfinity })
            Throws<ArgumentException>(() => CameraZoom.Format(value), "saved invalid zoom");
        foreach (string[] invalid in new[] {
            new[] { "--zoom" }, new[] { "--zoom", "1", "--zoom", "1.25" },
            new[] { "--zoom", "1.5", "--remove" }, new[] { "--zoom", "1", "--verify" }
        })
            Throws<ArgumentException>(() => Manager.Run(new[] { "--game", "ra3" }.Concat(invalid).ToArray(), TextWriter.Null),
                                      "accepted conflicting zoom arguments");
    }

    // Resolve the real camera path in an isolated, verified image, without running it.
    static void ZoomProfile(Game game, string exe)
    {
        byte[] img = Program.MapImage(File.ReadAllBytes(exe));
        var profile = Program.FindZoomSites(img, game);
        bool cnc3 = game.Id == "tw" || game.Id == "kw";
        Check(profile != null && profile.Network != 0, "missing camera or session guard for " + game.Id);
        Check(profile.MaxReads.Length == (cnc3 ? 2 : 1) && profile.Length == (cnc3 ? 7 : 10), "camera layout");
        const int imageBase = 0x400000;
        var first = img.Skip((int)profile.MaxReads[0] - imageBase).Take(profile.Length).ToArray();
        foreach (uint site in profile.MaxReads)
        {
            int off = (int)site - imageBase;
            Check(first.SequenceEqual(img.Skip(off).Take(profile.Length)), "inconsistent maximum getters");
            img[off] ^= 1;
            Check(Program.FindZoomSites(img, game) == null, "accepted changed zoom getter");
            img[off] ^= 1;
        }
        Check((profile.WheelPosition != 0 && profile.WheelBounds != 0) == cnc3, "wheel coordinate profile");
        if (cnc3)
        {
            int offset = (int)profile.WheelBounds + 9 - imageBase;
            img[offset] ^= 4;
            Check(Program.FindZoomSites(img, game) == null, "accepted mismatched wheel windows");
            img[offset] ^= 4;
        }
        int depth = (int)profile.FarPlane - imageBase;
        Check(profile.Cnc3 == cnc3 && depth > 0, "camera depth profile");
        img[depth] ^= 1;
        Check(Program.FindZoomSites(img, game) == null, "accepted broken far clip reference");
        img[depth] ^= 1;
        // A changed second load, an unaligned pair and a missing singleton must
        // all disable the optional camera modification. Never change the file.
        byte[] net = BitConverter.GetBytes(profile.Network);
        var offsets = new System.Collections.Generic.List<int>();
        for (int i = 0; i < img.Length - 4; ++i)
            if (img[i] == net[0] && BitConverter.ToUInt32(img, i) == profile.Network) offsets.Add(i);
        foreach (int off in offsets)
            if (off >= 2 && img[off - 2] == 0x8B && img[off - 1] == 0x0D) img[off] ^= 4;
        Check(Program.FindZoomSites(img, game) == null, "accepted mismatched network guard");
        foreach (int off in offsets) img[off] = (byte)(net[0] ^ 1);
        Check(Program.FindZoomSites(img, game) == null, "accepted misaligned session address");
        foreach (int off in offsets) Array.Clear(img, off, 4);
        Check(Program.FindZoomSites(img, game) == null, "accepted missing network guard");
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
            Check(Options.Read(config).Zoom == CameraZoom.Original && app.Inspect().Zoom == CameraZoom.Original,
                  "legacy config changed the original zoom");
            foreach (string value in new[] { "", "1.75", "abc", "NaN" })
            {
                File.WriteAllText(config, ini + "Zoom=" + value + "\r\n");
                Throws<ArgumentException>(() => Options.Read(config), "accepted malformed live zoom");
                Check(app.Inspect().NeedsRepair && app.Inspect().Cap == 0, "invalid zoom changed the cap");
            }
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

    static byte[] MakeSyntheticPe32(int size)
    {
        byte[] buf = new byte[size];
        buf[0] = (byte)'M'; buf[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(buf, 0x3C);
        buf[0x80] = (byte)'P'; buf[0x81] = (byte)'E';
        BitConverter.GetBytes((ushort)0x014C).CopyTo(buf, 0x84);
        BitConverter.GetBytes((ushort)0x0103).CopyTo(buf, 0x96);
        BitConverter.GetBytes((ushort)0x010B).CopyTo(buf, 0x98);
        for (int i = 0x200; i < size; i++) buf[i] = (byte)((i * 37 + 13) & 0xFF);
        using (var ms = new MemoryStream(buf, false))
        {
            uint sum = LargeAddressAware.ComputeCheckSum(ms, 0xD8, 0x96, null);
            BitConverter.GetBytes(sum).CopyTo(buf, 0xD8);
        }
        return buf;
    }

    static void LaaUnit(string root)
    {
        // Multi-chunk (>64 KB) odd-length PE32 verifies streaming checksum folding.
        byte[] stock = MakeSyntheticPe32(70001);
        int charsOff, cksumOff;
        ushort chars;
        uint cksum;
        Check(LargeAddressAware.TryReadHeader(stock, stock.Length, out charsOff, out chars, out cksumOff, out cksum), "PE32 header parse");
        Check(charsOff == 0x96 && chars == 0x0103 && cksumOff == 0xD8, "PE32 offsets");

        byte[] laaWithSum = (byte[])stock.Clone();
        BitConverter.GetBytes((ushort)(chars | LargeAddressAware.Flag)).CopyTo(laaWithSum, charsOff);
        using (var ms = new MemoryStream(laaWithSum, false))
            BitConverter.GetBytes(LargeAddressAware.ComputeCheckSum(ms, cksumOff, charsOff, null)).CopyTo(laaWithSum, cksumOff);

        byte[] laaNtCore = (byte[])stock.Clone();
        BitConverter.GetBytes((ushort)(chars | LargeAddressAware.Flag)).CopyTo(laaNtCore, charsOff);

        byte[] tampered = (byte[])laaWithSum.Clone();
        tampered[0x400] ^= 0x01;

        var game = Game.All[0];
        // Check checksum delta property & header helpers using actual stock Steam copy if tested in SteamCopies;
        // here verify streaming checksum equality and round-trip directly.
        Check(BitConverter.ToUInt16(laaWithSum, charsOff) == 0x0123, "LAA flag set");
        Check(BitConverter.ToUInt32(laaWithSum, cksumOff) != cksum, "LAA checksum updated");
        using (var ms = new MemoryStream(laaWithSum, false))
        {
            uint recomputed = LargeAddressAware.ComputeCheckSum(ms, cksumOff, charsOff, (ushort)(chars & ~LargeAddressAware.Flag));
            Check(recomputed == cksum, "stock checksum round-trip");
        }
        using (var ms = new MemoryStream(laaNtCore, false))
            Check(LargeAddressAware.ComputeCheckSum(ms, cksumOff, charsOff, null) != cksum, "NTCore checksum differs");
        Check(!LargeAddressAware.TryReadHeader(new byte[32], 32, out charsOff, out chars, out cksumOff, out cksum), "short buffer rejected");
        string synth = Path.Combine(root, "synth.exe");
        try
        {
            File.WriteAllBytes(synth, laaWithSum);
            Check(LargeAddressAware.IsEnabled(synth), "IsEnabled true");
            File.WriteAllBytes(synth, stock);
            Check(!LargeAddressAware.IsEnabled(synth), "IsEnabled false");
        }
        finally { if (File.Exists(synth)) File.Delete(synth); }
        Check(BitConverter.ToUInt32(tampered, 0x400) != BitConverter.ToUInt32(laaWithSum, 0x400), "tampered fixture differs");
        Check(game != null, "game table loaded");

        Throws<ArgumentException>(() => Manager.Run(new[] { "--game", "ra3", "--fps", "60", "--laa", "--no-laa" }, TextWriter.Null), "conflicting LAA flags accepted");
        Throws<ArgumentException>(() => Manager.Run(new[] { "--game", "ra3", "--verify", "--laa" }, TextWriter.Null), "--verify --laa accepted");
        Throws<ArgumentException>(() => Manager.Run(new[] { "--game", "ra3", "--remove", "--laa" }, TextWriter.Null), "--remove --laa accepted");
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
            if (LargeAddressAware.IsEnabled(exe)) LargeAddressAware.SetFlag(game, exe, false);
            ZoomProfile(game, exe);
            var app = new Installation(game, folder);
            string[] target = { "--dir", folder, "--game", game.Id };
            Action<string[]> run = args => Check(Manager.Run(target.Concat(args).ToArray(), TextWriter.Null) == 0, "CLI error");
            run(new[] { "--verify" });
            run(new[] { "--fps", "144", "--stats" });
            Check(app.Inspect().Installed && !app.Inspect().NeedsRepair && app.Inspect().Stats, "install failed");
            Check(Game.Hash(File.ReadAllBytes(exe)) == game.Sha256 && !app.Inspect().LargeAddressAware, "stock install modified exe");
            string module = Path.Combine(dir, Game.Module);
            string adapter = Path.Combine(dir, game.Adapter);
            string ini = Path.Combine(dir, Game.Settings);
            using (var hold = File.Open(module, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Check(Options.Read(ini).Zoom == CameraZoom.Original, "fresh install changed the camera");
                run(new[] { "--zoom", "1.5" });
                var zoomed = Options.Read(ini);
                Check(zoomed.Zoom == 1.5f && zoomed.Cap == 144 && zoomed.Stats, "zoom-only edit changed FPS or CSV");
                var before = File.ReadAllText(ini);
                Throws<ArgumentException>(() => run(new[] { "--zoom", "1.6" }), "accepted unsafe limit");
                Check(File.ReadAllText(ini) == before, "invalid input changed settings");
                run(new[] { "--fps", "73" });
                Check(Options.Read(ini).Cap == 73 && !Options.Read(ini).Stats, "live edit failed");
                Check(Options.Read(ini).Zoom == 1.5f && app.Inspect().Zoom == 1.5f, "cap edit lost zoom");
                run(new[] { "--fps", "120", "--zoom", "1.25" });
                Check(Options.Read(ini).Cap == 120 && app.Inspect().Zoom == 1.25f, "combined zoom and cap");
                run(new[] { "--zoom", "1" });
                Check(Options.Read(ini).Zoom == CameraZoom.Original, "failed to restore default zoom");
                run(new[] { "--fps", "Unlimited" });
                Check(Options.Read(ini).Cap == FrameRate.Unlimited, "unlimited failed");
            }
            // Opt-in LAA enable, live edit while EXE+module are locked, disable, and restore.
            run(new[] { "--fps", "60", "--laa" });
            Check(app.Inspect().LargeAddressAware && app.Inspect().ManagedLargeAddressAware, "LAA enable state wrong");
            Check(Game.Hash(File.ReadAllBytes(exe)) != game.Sha256, "LAA did not update exe");
            run(new[] { "--verify" });
            using (var holdMod = File.Open(module, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var holdExe = File.Open(exe, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                run(new[] { "--fps", "73" });
                Check(Options.Read(ini).Cap == 73 && app.Inspect().LargeAddressAware, "live edit with LAA failed");
                run(new[] { "--zoom", "1.25" });
                Check(Options.Read(ini).Zoom == 1.25f && app.Inspect().ManagedLargeAddressAware, "zoom lost LAA");
            }
            run(new[] { "--fps", "60", "--no-laa" });
            Check(Game.Hash(File.ReadAllBytes(exe)) == game.Sha256 && !app.Inspect().LargeAddressAware, "LAA disable did not restore exact stock exe");
            run(new[] { "--fps", "60", "--laa" });
            Check(app.Inspect().LargeAddressAware, "LAA re-enable failed");
            run(new[] { "--remove" });
            Check(Directory.GetFiles(dir).Single() == exe, "LAA uninstall left files");
            Check(Game.Hash(File.ReadAllBytes(exe)) == game.Sha256 && !app.Inspect().LargeAddressAware, "LAA uninstall did not restore exact stock exe");

            // Simulate external NTCore-style LAA patch (bit set, CheckSum untouched).
            byte[] ext = File.ReadAllBytes(exe);
            int co, cso; ushort ch; uint cs;
            Check(LargeAddressAware.TryReadHeader(ext, ext.Length, out co, out ch, out cso, out cs), "steam PE header");
            BitConverter.GetBytes((ushort)(ch | LargeAddressAware.Flag)).CopyTo(ext, co);
            File.WriteAllBytes(exe, ext);
            run(new[] { "--verify" });
            run(new[] { "--fps", "60" });
            Check(app.Inspect().LargeAddressAware && !app.Inspect().ManagedLargeAddressAware, "external LAA marked as managed");
            run(new[] { "--remove" });
            Check(LargeAddressAware.IsEnabled(exe), "uninstall removed pre-existing external LAA");
            run(new[] { "--fps", "60", "--no-laa" });
            Check(Game.Hash(File.ReadAllBytes(exe)) == game.Sha256, "explicit --no-laa did not restore external LAA");

            if (game.HasMultiplayer)
            {
                run(new[] { "--fps", "60", "--steam-p2p" });
                Check(app.Inspect().SteamP2P && Options.Read(ini).SteamP2P, "Steam P2P enable failed");
                run(new[] { "--verify" });
                using (var holdMod = File.Open(module, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    run(new[] { "--fps", "75" });
                    Check(Options.Read(ini).Cap == 75 && Options.Read(ini).SteamP2P, "live edit lost Steam P2P");
                    run(new[] { "--zoom", "1.5" });
                    Check(Options.Read(ini).SteamP2P && app.Inspect().Zoom == 1.5f, "zoom lost P2P");
                    run(new[] { "--fps", "60", "--no-steam-p2p" });
                    Check(!app.Inspect().SteamP2P && !Options.Read(ini).SteamP2P, "Steam P2P disable failed");
                }
                run(new[] { "--fps", "60", "--steam-p2p" });
                run(new[] { "--remove" });
                Check(Directory.GetFiles(dir).Single() == exe, "Steam P2P uninstall left files");
            }

            run(new[] { "--fps", "60" });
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

    static void SteamP2PUnit()
    {
        // 1. VirtualLanCodec round-trip & malformed rejection
        byte[] sample = Encoding.ASCII.GetBytes("HELLO_LAN_BROADCAST");
        byte[] wire = VirtualLanCodec.Pack(8086, 8087, true, sample, 0, sample.Length);
        ushort sp, dp; bool bcast; byte[] body;
        Check(VirtualLanCodec.TryUnpack(wire, wire.Length, out sp, out dp, out bcast, out body), "codec unpack valid");
        Check(sp == 8086 && dp == 8087 && bcast && body.SequenceEqual(sample), "codec round-trip mismatch");
        Check(!VirtualLanCodec.TryUnpack(wire, 7, out sp, out dp, out bcast, out body), "codec accepted truncated");
        byte[] bad = (byte[])wire.Clone(); bad[0] = (byte)'X';
        Check(!VirtualLanCodec.TryUnpack(bad, bad.Length, out sp, out dp, out bcast, out body), "codec accepted bad magic");
        bad = (byte[])wire.Clone(); bad[2] = 99;
        Check(!VirtualLanCodec.TryUnpack(bad, bad.Length, out sp, out dp, out bcast, out body), "codec accepted bad version");

        // 2. Virtual IP derivation, collision resolution, formatting, and parsing
        ulong sidA = 76561198000000001UL, sidB = 76561198000000002UL, sidStranger = 76561198099999999UL;
        uint vipA = VirtualLanCodec.SteamIdToVirtualIp(sidA);
        uint vipB = VirtualLanCodec.SteamIdToVirtualIp(sidB);
        Check(vipA == VirtualLanCodec.SteamIdToVirtualIp(sidA), "vip deterministic");
        Check(VirtualLanCodec.IsVirtualIp(vipA) && VirtualLanCodec.IsVirtualIp(vipB), "vip in 10.240.x.y");
        uint b3A = (vipA >> 24) & 0xFFu;
        Check(b3A >= 1 && b3A <= 254, "vip host octet in 1..254");
        var used = new System.Collections.Generic.HashSet<uint> { vipA };
        uint resolved = VirtualLanCodec.ResolveCollision(vipA, used);
        Check(resolved != vipA && VirtualLanCodec.IsVirtualIp(resolved), "collision resolved");
        uint parsedVip;
        Check(VirtualLanCodec.TryParseVirtualIp(VirtualLanCodec.FormatIp(vipA), out parsedVip) && parsedVip == vipA, "vip parse round-trip");
        Check(!VirtualLanCodec.TryParseVirtualIp("192.168.1.10", out parsedVip), "non-virtual ip accepted");
        Check(!VirtualLanCodec.TryParseVirtualIp("10.240.1.255", out parsedVip), "broadcast ip accepted as peer vip");
        Check(VirtualLanCodec.IsBroadcastIp(0xFFFFFFFFu), "255.255.255.255 is broadcast");
        Check(VirtualLanCodec.IsBroadcastIp(0xFFFFF00Au), "10.240.255.255 is broadcast");
        Check(!VirtualLanCodec.IsBroadcastIp(vipA), "unicast vip not broadcast");

        // 3. +connect_lobby parsing
        Check(VirtualLanCodec.ParseConnectLobbyArg("ra3.exe +connect_lobby 109775245010085063 -ui") == 109775245010085063UL, "parse +connect_lobby");
        Check(VirtualLanCodec.ParseConnectLobbyArg("109775245010085063") == 109775245010085063UL, "parse direct lobby id");
        Check(VirtualLanCodec.ParseConnectLobbyArg("ra3.exe -win") == 0, "parse no lobby arg");

        // 4. Two-peer VirtualLanRouter simulation
        var routerA = new VirtualLanRouter { LocalSteamId = sidA, LocalVirtualIp = vipA };
        var routerB = new VirtualLanRouter { LocalSteamId = sidB, LocalVirtualIp = vipB };
        int bcastSent = 0;
        routerA.SendToPeer = (dst, pkt, len) =>
        {
            if (dst == sidB) { bcastSent++; routerB.DeliverInbound(sidA, pkt, len); }
        };
        routerB.SendToPeer = (dst, pkt, len) =>
        {
            if (dst == sidA) routerA.DeliverInbound(sidB, pkt, len);
        };
        var peers = new[] {
            new PeerInfo { SteamId = sidA, VirtualIp = vipA, LanPort = 8086, Name = "A" },
            new PeerInfo { SteamId = sidB, VirtualIp = vipB, LanPort = 8086, Name = "B" }
        };
        routerA.UpdatePeers(peers);
        routerB.UpdatePeers(peers);

        IntPtr sockA86 = new IntPtr(101), sockA88 = new IntPtr(102);
        IntPtr sockB86 = new IntPtr(201), sockB88 = new IntPtr(202);
        routerA.RegisterSocket(sockA86); routerA.OnBind(sockA86, 8086, true);
        routerA.RegisterSocket(sockA88); routerA.OnBind(sockA88, 8088, true);
        routerB.RegisterSocket(sockB86); routerB.OnBind(sockB86, 8086, true);
        routerB.RegisterSocket(sockB88); routerB.OnBind(sockB88, 8088, true);

        // Broadcast scan across 8086..8093 -> dedup sends exactly 1 packet to B:8086
        byte[] disc = Encoding.ASCII.GetBytes("LAN_PING");
        for (ushort port = VirtualLanCodec.LanPortMin; port <= VirtualLanCodec.LanPortMax; port++)
            Check(routerA.RouteOutbound(sockA86, 8086, 0xFFFFFFFFu, port, disc, disc.Length) == OutboundAction.Handled, "bcast handled");
        Check(bcastSent == 1, "8x broadcast dedup expected 1 send, got " + bcastSent);
        Check(routerB.HasInbound(sockB86) && routerB.PeekInboundSize(sockB86) == disc.Length, "B queued discovery");
        uint fromIp; ushort fromPort; byte[] rx;
        Check(routerB.TryDequeueInbound(sockB86, out fromIp, out fromPort, out rx), "B dequeue discovery");
        Check(fromIp == vipA && fromPort == 8086 && rx.SequenceEqual(disc), "B discovery sender mismatch");

        // Unicast reply on 8086 + gameplay packets on 8088
        byte[] reply = Encoding.ASCII.GetBytes("LAN_PONG");
        Check(routerB.RouteOutbound(sockB86, 8086, vipA, 8086, reply, reply.Length) == OutboundAction.Handled, "unicast reply handled");
        Check(routerA.TryDequeueInbound(sockA86, out fromIp, out fromPort, out rx) && fromIp == vipB && rx.SequenceEqual(reply), "A received reply");

        byte[] gamePkt = Encoding.ASCII.GetBytes("FRAME_CMD_42");
        Check(routerA.RouteOutbound(sockA88, 8088, vipB, 8088, gamePkt, gamePkt.Length) == OutboundAction.Handled, "game pkt handled");
        Check(routerB.TryDequeueInbound(sockB88, out fromIp, out fromPort, out rx) && fromPort == 8088 && rx.SequenceEqual(gamePkt), "B received game pkt");

        // Self-unicast loopback
        byte[] loop = Encoding.ASCII.GetBytes("SELF");
        Check(routerA.RouteOutbound(sockA88, 8088, vipA, 8088, loop, loop.Length) == OutboundAction.Handled, "self loopback handled");
        Check(routerA.TryDequeueInbound(sockA88, out fromIp, out fromPort, out rx) && fromIp == vipA && rx.SequenceEqual(loop), "self loopback rx");

        // Wire self-loopback gate
        byte[] selfWire = VirtualLanCodec.Pack(8088, 8088, false, loop, 0, loop.Length);
        routerA.UpdatePeers(new PeerInfo[0]);
        Check(!routerA.DeliverInbound(sidA, selfWire, selfWire.Length), "self wire dropped when disabled");
        routerA.AllowSelfLoopback = true;
        Check(routerA.DeliverInbound(sidA, selfWire, selfWire.Length) && routerA.TryDequeueInbound(sockA88, out fromIp, out fromPort, out rx), "self wire allowed when enabled");
        routerA.AllowSelfLoopback = false;
        routerA.UpdatePeers(peers);

        // Stranger packet rejected
        byte[] evil = VirtualLanCodec.Pack(8086, 8086, false, loop, 0, loop.Length);
        Check(!routerB.DeliverInbound(sidStranger, evil, evil.Length) && !routerB.HasInbound(sockB86), "stranger packet dropped");

        // Departed peer unicast silently Handled (no socket error)
        routerA.UpdatePeers(new[] { peers[0] });
        Check(routerA.RouteOutbound(sockA88, 8088, vipB, 8088, gamePkt, gamePkt.Length) == OutboundAction.Handled, "departed peer drop handled");
        // Solo broadcast passes through to real LAN
        Check(routerA.RouteOutbound(sockA86, 8086, 0xFFFFFFFFu, 8086, disc, disc.Length) == OutboundAction.PassThrough, "solo bcast passthrough");

        // 5. CLI flag validation
        Throws<ArgumentException>(() => Manager.Run(new[] { "--game", "ra3", "--fps", "60", "--steam-p2p", "--no-steam-p2p" }, TextWriter.Null), "conflicting P2P flags accepted");
        Throws<ArgumentException>(() => Manager.Run(new[] { "--game", "ra3", "--verify", "--steam-p2p" }, TextWriter.Null), "--verify --steam-p2p accepted");
        Throws<ArgumentException>(() => Manager.Run(new[] { "--game", "uprising", "--fps", "60", "--steam-p2p" }, TextWriter.Null), "uprising --steam-p2p accepted");
    }

    static int Main(string[] args)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "SageFramePacer-" + Guid.NewGuid().ToString("N")));
        try
        {
            Rates();
            ZoomSettings();
            Clocks();
            LaaUnit(root.FullName);
            SteamP2PUnit();
            Files(root.FullName);
            if (args.Length == 1 && args[0] == "--steam") SteamCopies(root.FullName);
            else if (args.Length != 0) throw new ArgumentException("Use Tests.exe [--steam].");
            Console.WriteLine("{0} checks passed.", assertions);
            return 0;
        }
        finally { root.Delete(true); }
    }
}
