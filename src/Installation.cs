// SageFramePacer, 2026. GPL-3.0-or-later.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace SageFramePacer
{
    internal sealed class InstallState
    {
        public bool Installed, Stats, NeedsRepair, LargeAddressAware, ManagedLargeAddressAware, SteamP2P;
        public const string RepairMessage = "Some patch files or settings are missing or invalid. Close the game and apply a cap again to repair.";
        public int Cap = 60;
        public float Zoom = CameraZoom.Original;
        public string Conflict;
        public bool CanApply { get { return Conflict == null; } }
    }

    internal sealed class Installation
    {
        readonly Game game;
        readonly string exe, dir, config, module, adapter;

        public Installation(Game selected, string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("Choose the game folder first.");
            game = selected;
            exe = Path.GetFullPath(Path.Combine(folder, game.RelativeExe));
            dir = Path.GetDirectoryName(exe);
            config = Path.Combine(dir, Game.Settings);
            module = Path.Combine(dir, Game.Module);
            adapter = Path.Combine(dir, game.Adapter);
        }

        static byte[] Resource(string name)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (stream == null) throw new InvalidDataException("This build is missing " + name + ".");
                using (var bytes = new MemoryStream())
                {
                    stream.CopyTo(bytes);
                    return bytes.ToArray();
                }
            }
        }

        // Use a bounded stream buffer even for the full game executable.
        // A cap change should not allocate another copy of the game image.
        static string FileHash(string path)
        {
            using (var sha = SHA256.Create())
            using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                                               65536, FileOptions.SequentialScan))
                return BitConverter.ToString(sha.ComputeHash(reader)).Replace("-", "");
        }

        static bool Unchanged(string path, string hash)
        {
            return !File.Exists(path) || FileHash(path) == hash;
        }

        public InstallState Inspect()
        {
            var state = new InstallState();
            state.LargeAddressAware = SageFramePacer.LargeAddressAware.IsEnabled(exe);
            foreach (string path in new[] { adapter, module, config, Path.Combine(dir, Game.Log), Path.Combine(dir, Game.Metrics) })
                if (Directory.Exists(path) || (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0))
                {
                    state.Conflict = "A folder or link is in the way at " + path;
                    return state;
                }
            if (File.Exists(config))
            {
                var lines = Options.ReadLines(config);
                if (lines.Length == 0 || lines[0] != Options.Header || Options.Value(lines, "Game") != game.Id)
                    state.Conflict = "Unrecognized settings file. Check " + config;
                else if (!Unchanged(adapter, Options.Value(lines, "AdapterSHA256")) ||
                         !Unchanged(module, Options.Value(lines, "RuntimeSHA256")))
                    state.Conflict = "The installed DLLs have changed. Check for other mods in " + dir;
                else
                {
                    state.Installed = true;
                    string stats = Options.Value(lines, "Stats");
                    string laaVal = Options.Value(lines, "LAA");
                    string p2pVal = Options.Value(lines, "SteamP2P");
                    state.Stats = stats == "1";
                    state.ManagedLargeAddressAware = laaVal == "1";
                    state.SteamP2P = game.HasMultiplayer && p2pVal == "1";
                    state.NeedsRepair = !File.Exists(module) || !File.Exists(adapter) || (stats != "0" && stats != "1")
                                        || (laaVal != "" && laaVal != "0" && laaVal != "1")
                                        || (p2pVal != "" && p2pVal != "0" && p2pVal != "1")
                                        || (state.ManagedLargeAddressAware && !state.LargeAddressAware);
                    try { state.Cap = FrameRate.Parse(Options.Value(lines, "FPS")); }
                    catch (ArgumentException) { state.NeedsRepair = true; }
                    try { state.Zoom = Options.ReadZoom(lines); }
                    catch (ArgumentException) { state.NeedsRepair = true; }
                }
            }
            else if (File.Exists(adapter) || File.Exists(module))
                state.Conflict = "An existing mod uses " + (File.Exists(adapter) ? adapter : module) + ". It will be left alone.";
            else if (File.Exists(Path.Combine(dir, Game.Log)) || File.Exists(Path.Combine(dir, Game.Metrics)))
                state.Conflict = "Move the old SageFramePacer log files out of " + dir + " first.";
            return state;
        }

        public void Verify()
        {
            if (!File.Exists(exe)) throw new FileNotFoundException("Choose the folder containing " + game.RelativeExe + ".");
            if (dir.Length > 220) throw new IOException("The game folder path is too long. Choose a shorter path.");
            bool laa;
            if (!LargeAddressAware.MatchesPath(game, exe, out laa))
                throw new InvalidDataException("Unsupported executable. This release requires the unmodified Steam build of " +
                                               game.Title + " " + game.Version + ".");
        }

        // Resolve omitted options under the installation lock so a zoom-only edit
        // preserves the latest frame rate, diagnostics and multiplayer settings.
        public void Apply(int? cap, bool? stats, bool? laa = null, bool? steamP2P = null, float? zoom = null)
        {
            if (steamP2P == true && !game.HasMultiplayer)
                throw new ArgumentException(game.Title + " is single-player only and does not support Steam P2P matchmaking.");
            if (cap.HasValue) FrameRate.Parse(FrameRate.Format(cap.Value));
            if (zoom.HasValue) CameraZoom.Format(zoom.Value);
            Verify();
            byte[] native = Resource(game.Adapter), managed = Resource(Game.Module);
            Change(cap, stats, laa, steamP2P, zoom, native, managed);
        }

        public void Restore()
        {
            // After a Steam update the executable hash may have changed. Restore
            // only cares about the identity of the patch's own files.
            Change(null, null, null, null, null, null, null);
        }

        void EnsureGameNotRunning()
        {
            foreach (var process in Process.GetProcessesByName(Path.GetFileName(exe)))
                using (process)
                {
                    bool running;
                    try { running = !process.HasExited && string.Equals(process.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase); }
                    catch (InvalidOperationException) { continue; }
                    catch (System.ComponentModel.Win32Exception) { running = true; }
                    if (running) throw new IOException("Close " + game.Title + " before installing, updating or removing the patch.");
                }
        }

        void Change(int? cap, bool? stats, bool? laa, bool? steamP2P, float? zoom, byte[] native, byte[] managed)
        {
            bool remove = native == null;
            using (var gate = new Mutex(false, @"Local\SageFramePacer-" + game.Id))
            {
                try
                {
                    if (!gate.WaitOne(0)) throw new IOException("Another instance is already updating this game.");
                }
                catch (AbandonedMutexException) { }
                try
                {
                    InstallState state = Inspect();
                    if (state.Conflict != null) throw new IOException(state.Conflict);
                    if (remove && !state.Installed) return;

                    if (remove)
                    {
                        EnsureGameNotRunning();
                        bool isLaa;
                        bool restoreExe = state.ManagedLargeAddressAware && File.Exists(exe)
                                          && LargeAddressAware.MatchesPath(game, exe, out isLaa) && isLaa;
                        var files = new List<string> { Path.Combine(dir, Game.Metrics), Path.Combine(dir, Game.Log), module, config, adapter };
                        if (restoreExe) LargeAddressAware.SetFlag(game, exe, false);
                        try { Replace(files.ToArray(), null); }
                        catch
                        {
                            if (restoreExe)
                            {
                                try { LargeAddressAware.SetFlag(game, exe, true); } catch { }
                            }
                            throw;
                        }
                        return;
                    }

                    bool currentExeLaa = LargeAddressAware.IsEnabled(exe);
                    bool targetExeLaa = laa.HasValue ? laa.Value : currentExeLaa;
                    bool managedLaa;
                    if (laa.HasValue)
                        managedLaa = laa.Value ? (state.ManagedLargeAddressAware || !currentExeLaa) : false;
                    else
                        managedLaa = state.ManagedLargeAddressAware;

                    bool targetP2P = game.HasMultiplayer && (steamP2P.HasValue ? steamP2P.Value : state.SteamP2P);

                    byte[] settings = Encoding.ASCII.GetBytes(string.Join("\r\n", Options.Header, "Game=" + game.Id,
                        "FPS=" + FrameRate.Format(cap ?? state.Cap), "Stats=" + ((stats ?? state.Stats) ? "1" : "0"),
                        "Zoom=" + CameraZoom.Format(zoom ?? state.Zoom),
                        "LAA=" + (managedLaa ? "1" : "0"),
                        "SteamP2P=" + (targetP2P ? "1" : "0"),
                        "AdapterSHA256=" + Game.Hash(native),
                        "RuntimeSHA256=" + Game.Hash(managed), ""));

                    // With identical installed binaries and unchanged LAA state, replace only the INI.
                    // The active game picks it up at the next settings check.
                    if (targetExeLaa == currentExeLaa && state.Installed && !state.NeedsRepair
                        && File.Exists(adapter) && File.Exists(module)
                        && Game.Hash(managed) == FileHash(module)
                        && Game.Hash(native) == FileHash(adapter))
                    {
                        PublishSettings(config, settings);
                        return;
                    }

                    EnsureGameNotRunning();
                    bool changeExe = targetExeLaa != currentExeLaa;
                    if (changeExe) LargeAddressAware.SetFlag(game, exe, targetExeLaa);
                    try
                    {
                        Replace(new[] { module, config, adapter }, new[] { managed, settings, native });
                    }
                    catch
                    {
                        if (changeExe)
                        {
                            try { LargeAddressAware.SetFlag(game, exe, currentExeLaa); } catch { }
                        }
                        throw;
                    }
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        internal static void PublishSettings(string path, byte[] settings)
        {
            string next = path + "." + Guid.NewGuid().ToString("N").Substring(0, 10);
            var stream = new FileStream(next, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (stream) stream.Write(settings, 0, settings.Length);
                File.Replace(next, path, null);
            }
            finally { if (File.Exists(next)) File.Delete(next); }
        }

        // A recently unloaded image can be renamed before Windows releases
        // its last mapping. Retry only the exact files from this transaction.
        internal static void DeleteBackup(string path)
        {
            for (int attempt = 0; ; ++attempt)
            {
                try { File.Delete(path); return; }
                catch (UnauthorizedAccessException) { if (attempt == 12) throw; }
                catch (IOException error)
                {
                    int code = error.HResult & 0xffff;
                    if ((code != 32 && code != 33) || attempt == 12) throw;
                }
                Thread.Sleep(Math.Min(200, 20 * (attempt + 1)));
            }
        }

        // Prepare everything before removing a single file. Disable the game's
        // adapter first, re-enable it last and put back the previous set on error.
        internal static void Replace(string[] paths, byte[][] payload)
        {
            string suffix = "." + Guid.NewGuid().ToString("N").Substring(0, 10);
            foreach (string path in paths)
                if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
                    throw new IOException("A patch file is read-only. Check " + path);
            var saved = new List<string>();
            var added = new List<string>();
            var staged = new List<string>();
            try
            {
                if (payload != null)
                {
                    for (int i = 0; i < paths.Length; ++i)
                    {
                        string stage = paths[i] + suffix;
                        using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            staged.Add(stage);
                            stream.Write(payload[i], 0, payload[i].Length);
                        }
                    }
                }
                for (int i = paths.Length - 1; i >= 0; --i)
                    if (File.Exists(paths[i]))
                    {
                        File.Move(paths[i], paths[i] + suffix + ".old");
                        saved.Add(paths[i]);
                    }
                for (int i = 0; i < staged.Count; ++i)
                {
                    File.Move(staged[i], paths[i]);
                    added.Add(paths[i]);
                }
                // The adapter is removed first and is the file most likely
                // still to be mapped. Keep the whole set available for
                // rollback until that first backup can actually be deleted.
                if (saved.Count > 0)
                {
                    DeleteBackup(saved[0] + suffix + ".old");
                    saved.RemoveAt(0);
                }
            }
            catch
            {
                foreach (string path in added) File.Delete(path);
                saved.Reverse();
                foreach (string path in saved) File.Move(path + suffix + ".old", path);
                throw;
            }
            finally
            {
                foreach (string file in staged) if (File.Exists(file)) File.Delete(file);
            }
            string leftovers = "";
            foreach (string path in saved)
            {
                string file = path + suffix + ".old";
                try { DeleteBackup(file); }
                catch (UnauthorizedAccessException) { leftovers += " " + file; }
                catch (IOException) { leftovers += " " + file; }
            }
            if (leftovers != "")
                throw new IOException("Change applied. Windows kept these backup files open." + leftovers);
        }
    }
}
