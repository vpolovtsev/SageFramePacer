// SageFramePacer, 2026. GPL-3.0-or-later.
using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;

namespace SageFramePacer
{
    internal sealed class Game
    {
        public static readonly Game[] All = {
            new Game("ra3", "Red Alert 3", "1.13", "17480",
                "Command and Conquer Red Alert 3", @"Data\ra3_1.13.game", "d3d9.dll",
                "E4016847423869B3D4E6A5AE4C74228F2083C65E34416104635602C5526B3EEE", true),
            new Game("uprising", "Red Alert 3 Uprising", "1.1", "24800",
                "Command and Conquer Red Alert 3 Uprising", @"Data\ra3ep1_1.1.game", "d3d9.dll",
                "B1DA83EFD229570BAB9DE3A14E48B2D1E6128E302BD52384858FA8A413AE330B", false),
            new Game("tw", "Tiberium Wars", "1.10", "24790",
                "Command and Conquer 3 Tiberium Wars", @"RetailExe\1.10\cnc3game.dat", "dinput8.dll",
                "AF568A89B6D0D4F69EC690CF1D443539CB15AFE197B96AC3FC5BF0EC0A56D141", true),
            new Game("kw", "Kane's Wrath", "1.3", "24810",
                "Command and Conquer 3 - Kane's Wrath", @"RetailExe\1.3\cnc3ep1.dat", "dinput8.dll",
                "1716C954AB80CF05752F4A4A467D34313A95A55A408718270F96382E330572F3", true)
        };

        public readonly string Id, Title, Version, SteamId, Folder, RelativeExe, Adapter, Sha256;
        public readonly bool HasMultiplayer;
        public const string Settings = "SageFramePacer.ini";
        public const string Module = "SageFramePacer.Runtime.dll";
        public const string Log = "SageFramePacer.log";
        public const string Metrics = "SageFramePacer.csv";

        Game(string id, string title, string version, string steamId, string folder,
             string relativeExe, string adapter, string hash, bool hasMultiplayer)
        {
            Id = id; Title = title; Version = version; SteamId = steamId; Folder = folder;
            RelativeExe = relativeExe; Adapter = adapter; Sha256 = hash; HasMultiplayer = hasMultiplayer;
        }

        public static string Hash(byte[] data)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
        }

        public bool Matches(string path, byte[] file)
        {
            bool laa;
            return Matches(path, file, out laa);
        }

        public bool Matches(string path, byte[] file, out bool laa)
        {
            laa = false;
            return string.Equals(Path.GetFileName(path), Path.GetFileName(RelativeExe),
                                 StringComparison.OrdinalIgnoreCase) && LargeAddressAware.Matches(this, file, out laa);
        }

        public static Game ById(string id)
        {
            foreach (Game game in All)
                if (string.Equals(id, game.Id, StringComparison.OrdinalIgnoreCase)) return game;
            throw new ArgumentException("Choose a game (ra3, uprising, tw or kw).");
        }
    }

    internal static class LargeAddressAware
    {
        public const ushort Flag = 0x0020;
        const int BufferSize = 65536;

        public static bool TryReadHeader(byte[] buf, int count, out int charsOffset, out ushort chars,
                                         out int checksumOffset, out uint checksum)
        {
            charsOffset = checksumOffset = 0;
            chars = 0;
            checksum = 0;
            if (buf == null || count < 0x40 || buf[0] != 'M' || buf[1] != 'Z') return false;
            int pe = BitConverter.ToInt32(buf, 0x3C);
            if (pe < 0x40 || pe > count - 92) return false;
            if (buf[pe] != 'P' || buf[pe + 1] != 'E' || buf[pe + 2] != 0 || buf[pe + 3] != 0) return false;
            if (BitConverter.ToUInt16(buf, pe + 4) != 0x014C) return false;
            if (BitConverter.ToUInt16(buf, pe + 24) != 0x010B) return false;
            charsOffset = pe + 22;
            chars = BitConverter.ToUInt16(buf, charsOffset);
            checksumOffset = pe + 88;
            checksum = BitConverter.ToUInt32(buf, checksumOffset);
            return true;
        }

        static void PatchChunk(byte[] buf, int charsOffset, ushort? overrideChars,
                               int checksumOffset, uint? overrideChecksum)
        {
            if (overrideChars.HasValue)
            {
                ushort v = overrideChars.Value;
                buf[charsOffset] = (byte)(v & 0xFF);
                buf[charsOffset + 1] = (byte)(v >> 8);
            }
            if (overrideChecksum.HasValue)
            {
                uint c = overrideChecksum.Value;
                buf[checksumOffset] = (byte)(c & 0xFF);
                buf[checksumOffset + 1] = (byte)((c >> 8) & 0xFF);
                buf[checksumOffset + 2] = (byte)((c >> 16) & 0xFF);
                buf[checksumOffset + 3] = (byte)((c >> 24) & 0xFF);
            }
        }

        public static uint ComputeCheckSum(Stream stream, int checksumOffset, int charsOffset, ushort? overrideChars)
        {
            stream.Seek(0, SeekOrigin.Begin);
            byte[] buf = new byte[BufferSize];
            uint sum = 0;
            long total = 0;
            bool first = true;
            int read;
            while ((read = stream.Read(buf, 0, buf.Length)) > 0)
            {
                if (first)
                {
                    if (charsOffset + 2 > read || checksumOffset + 4 > read)
                        throw new InvalidDataException("PE header extends beyond first chunk.");
                    PatchChunk(buf, charsOffset, overrideChars, checksumOffset, 0u);
                    first = false;
                }
                int even = read & ~1;
                for (int i = 0; i < even; i += 2)
                {
                    sum += (uint)(buf[i] | (buf[i + 1] << 8));
                    sum = (sum & 0xFFFF) + (sum >> 16);
                }
                if ((read & 1) != 0)
                {
                    sum += buf[read - 1];
                    sum = (sum & 0xFFFF) + (sum >> 16);
                }
                total += read;
            }
            sum = (sum & 0xFFFF) + (sum >> 16);
            return unchecked(sum + (uint)total);
        }

        static string HashWithPatch(Stream stream, int charsOffset, ushort? overrideChars,
                                    int checksumOffset, uint? overrideChecksum)
        {
            stream.Seek(0, SeekOrigin.Begin);
            byte[] buf = new byte[BufferSize];
            bool first = true;
            using (var sha = SHA256.Create())
            {
                int read;
                while ((read = stream.Read(buf, 0, buf.Length)) > 0)
                {
                    if (first)
                    {
                        PatchChunk(buf, charsOffset, overrideChars, checksumOffset, overrideChecksum);
                        first = false;
                    }
                    sha.TransformBlock(buf, 0, read, null, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "");
            }
        }

        public static bool IsEnabled(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                                               FileShare.ReadWrite | FileShare.Delete))
                {
                    byte[] hdr = new byte[4096];
                    int count = fs.Read(hdr, 0, hdr.Length);
                    int charsOffset, checksumOffset;
                    ushort chars;
                    uint checksum;
                    return TryReadHeader(hdr, count, out charsOffset, out chars, out checksumOffset, out checksum)
                           && (chars & Flag) != 0;
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (ArgumentException) { return false; }
        }

        public static bool Matches(Game game, Stream stream, out bool laa, out bool checksumUpdated)
        {
            laa = false;
            checksumUpdated = false;
            stream.Seek(0, SeekOrigin.Begin);
            byte[] buf = new byte[BufferSize];
            bool first = true, hasHeader = false;
            int charsOffset = 0, checksumOffset = 0;
            ushort chars = 0;
            uint checksum = 0;
            string rawHash;
            using (var sha = SHA256.Create())
            {
                int read;
                while ((read = stream.Read(buf, 0, buf.Length)) > 0)
                {
                    if (first)
                    {
                        hasHeader = TryReadHeader(buf, read, out charsOffset, out chars, out checksumOffset, out checksum);
                        first = false;
                    }
                    sha.TransformBlock(buf, 0, read, null, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                rawHash = BitConverter.ToString(sha.Hash).Replace("-", "");
            }
            if (rawHash == game.Sha256)
            {
                laa = hasHeader && (chars & Flag) != 0;
                return true;
            }
            if (!hasHeader || (chars & Flag) == 0) return false;
            ushort stockChars = (ushort)(chars & ~Flag);
            uint stockSum = ComputeCheckSum(stream, checksumOffset, charsOffset, stockChars);
            if (HashWithPatch(stream, charsOffset, stockChars, checksumOffset, stockSum) == game.Sha256)
            {
                laa = true;
                checksumUpdated = true;
                return true;
            }
            if (HashWithPatch(stream, charsOffset, stockChars, checksumOffset, null) == game.Sha256)
            {
                laa = true;
                checksumUpdated = false;
                return true;
            }
            return false;
        }

        public static bool Matches(Game game, byte[] file, out bool laa)
        {
            bool checksumUpdated;
            using (var ms = new MemoryStream(file, false))
                return Matches(game, ms, out laa, out checksumUpdated);
        }

        public static bool MatchesPath(Game game, string path, out bool laa)
        {
            bool checksumUpdated;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                                           BufferSize, FileOptions.SequentialScan))
                return Matches(game, fs, out laa, out checksumUpdated);
        }

        static void DeleteWithRetry(string path)
        {
            for (int attempt = 0; ; ++attempt)
            {
                try { File.Delete(path); return; }
                catch (UnauthorizedAccessException) { if (attempt == 12) throw; }
                catch (IOException error)
                {
                    int code = error.HResult & 0xFFFF;
                    if ((code != 32 && code != 33) || attempt == 12) throw;
                }
                System.Threading.Thread.Sleep(Math.Min(200, 20 * (attempt + 1)));
            }
        }

        public static void SetFlag(Game game, string exePath, bool enable)
        {
            if ((File.GetAttributes(exePath) & FileAttributes.ReadOnly) != 0)
                throw new IOException("The game executable is read-only. Check " + exePath);

            int charsOffset, checksumOffset;
            ushort chars, nextChars;
            uint checksum, nextChecksum;
            using (var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                                           BufferSize, FileOptions.SequentialScan))
            {
                bool currentLaa, checksumUpdated;
                if (!Matches(game, fs, out currentLaa, out checksumUpdated))
                    throw new InvalidDataException("Unsupported executable. Refusing to modify " + exePath);
                if (currentLaa == enable) return;

                fs.Seek(0, SeekOrigin.Begin);
                byte[] hdr = new byte[BufferSize];
                int hdrCount = fs.Read(hdr, 0, hdr.Length);
                if (!TryReadHeader(hdr, hdrCount, out charsOffset, out chars, out checksumOffset, out checksum))
                    throw new InvalidDataException("Invalid PE32 header in " + exePath);

                nextChars = enable ? (ushort)(chars | Flag) : (ushort)(chars & ~Flag);
                if (enable)
                {
                    nextChecksum = ComputeCheckSum(fs, checksumOffset, charsOffset, nextChars);
                }
                else
                {
                    uint computed = ComputeCheckSum(fs, checksumOffset, charsOffset, nextChars);
                    if (HashWithPatch(fs, charsOffset, nextChars, checksumOffset, computed) == game.Sha256)
                        nextChecksum = computed;
                    else if (HashWithPatch(fs, charsOffset, nextChars, checksumOffset, null) == game.Sha256)
                        nextChecksum = checksum;
                    else
                        throw new InvalidDataException("Could not verify restored stock image for " + exePath);
                }
            }

            string suffix = "." + Guid.NewGuid().ToString("N").Substring(0, 10);
            string stage = exePath + suffix;
            string backup = exePath + suffix + ".old";
            bool movedOriginal = false;
            bool movedStage = false;
            try
            {
                using (var src = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                                                BufferSize, FileOptions.SequentialScan))
                using (var dst = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                                                BufferSize, FileOptions.SequentialScan))
                {
                    byte[] buf = new byte[BufferSize];
                    bool first = true;
                    int read;
                    while ((read = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (first)
                        {
                            PatchChunk(buf, charsOffset, nextChars, checksumOffset, nextChecksum);
                            first = false;
                        }
                        dst.Write(buf, 0, read);
                    }
                    dst.Flush(true);
                }

                if (!enable)
                {
                    string stageHash;
                    using (var sha = SHA256.Create())
                    using (var reader = new FileStream(stage, FileMode.Open, FileAccess.Read, FileShare.Read,
                                                       BufferSize, FileOptions.SequentialScan))
                        stageHash = BitConverter.ToString(sha.ComputeHash(reader)).Replace("-", "");
                    if (stageHash != game.Sha256)
                        throw new InvalidDataException("Staged executable failed stock SHA-256 verification.");
                }
                else
                {
                    bool isNowLaa;
                    if (!MatchesPath(game, stage, out isNowLaa) || !isNowLaa)
                        throw new InvalidDataException("Staged executable failed LAA verification.");
                }

                File.Move(exePath, backup);
                movedOriginal = true;
                File.Move(stage, exePath);
                movedStage = true;
                DeleteWithRetry(backup);
            }
            catch
            {
                if (movedStage && File.Exists(exePath)) File.Delete(exePath);
                if (movedOriginal && File.Exists(backup) && !File.Exists(exePath)) File.Move(backup, exePath);
                throw;
            }
            finally
            {
                if (File.Exists(stage)) File.Delete(stage);
            }
        }
    }

    internal sealed class Options
    {
        public const string Header = "; SageFramePacer 1";
        public readonly Game Game;
        public readonly int Cap;
        public readonly float Zoom;
        public readonly bool Stats;
        public readonly bool LargeAddressAware;
        public readonly bool SteamP2P;

        Options(Game game, int cap, float zoom, bool stats, bool largeAddressAware, bool steamP2P)
        {
            Game = game; Cap = cap; Zoom = zoom; Stats = stats; LargeAddressAware = largeAddressAware; SteamP2P = steamP2P;
        }

        internal static string Value(string[] lines, string key, string fallback = "")
        {
            foreach (string line in lines)
            {
                int split = line.IndexOf('=');
                if (split > 0 && line.Substring(0, split).Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                    return line.Substring(split + 1).Trim();
            }
            return fallback;
        }

        // Older installations predate the camera setting and keep the original distance.
        internal static float ReadZoom(string[] lines)
        {
            return CameraZoom.Parse(Value(lines, "Zoom", "1"));
        }

        internal static string[] ReadLines(string ini)
        {
            // A reader of the previous file must not block an atomic cap change.
            using (var input = File.Open(ini, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (input.Length > 4096) throw new InvalidDataException("Settings file is too large.");
                using (var reader = new StreamReader(input))
                    return reader.ReadToEnd().Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
            }
        }

        public static Options Read(string ini)
        {
            string[] lines = ReadLines(ini);
            if (lines.Length == 0 || lines[0] != Header) throw new InvalidDataException("Unrecognized settings file.");
            Game game = Game.ById(Value(lines, "Game"));
            return new Options(game, FrameRate.Parse(Value(lines, "FPS")), ReadZoom(lines),
                               Value(lines, "Stats") == "1", Value(lines, "LAA") == "1",
                               game.HasMultiplayer && Value(lines, "SteamP2P") == "1");
        }
    }

    internal static class CameraZoom
    {
        // Higher values can expose the far edge of the terrain on uneven maps.
        public const float Original = 1f;
        public static readonly float[] Presets = { Original, 1.25f, 1.5f };
        const string Help = "Choose 1, 1.25 or 1.5 for maximum zoom out.";

        public static float Parse(string value)
        {
            switch ((value ?? "").Trim())
            {
                case "1": case "1.0": case "1.00": return Original;
                case "1.25": return 1.25f;
                case "1.5": case "1.50": return 1.5f;
                default: throw new ArgumentException(Help);
            }
        }

        public static string Format(float value)
        {
            if (Array.IndexOf(Presets, value) < 0) throw new ArgumentException(Help);
            return value.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }

    internal static class FrameRate
    {
        public const int Unlimited = 0, Min = 30, Max = 1000;
        public const string Help = "Choose Unlimited or enter a whole number from 30 to 1000.";

        public static int Parse(string value)
        {
            string s = (value ?? "").Trim();
            if (s.Equals("Unlimited", StringComparison.OrdinalIgnoreCase) || s == "0") return Unlimited;
            int cap;
            if (!int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out cap) || cap < Min || cap > Max)
                throw new ArgumentException(Help);
            return cap;
        }

        public static string Format(int cap)
        {
            return cap == Unlimited ? "Unlimited" : cap.ToString(CultureInfo.InvariantCulture);
        }
    }
}
