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
                "E4016847423869B3D4E6A5AE4C74228F2083C65E34416104635602C5526B3EEE"),
            new Game("uprising", "Red Alert 3 Uprising", "1.1", "24800",
                "Command and Conquer Red Alert 3 Uprising", @"Data\ra3ep1_1.1.game", "d3d9.dll",
                "B1DA83EFD229570BAB9DE3A14E48B2D1E6128E302BD52384858FA8A413AE330B"),
            new Game("tw", "Tiberium Wars", "1.10", "24790",
                "Command and Conquer 3 Tiberium Wars", @"RetailExe\1.10\cnc3game.dat", "dinput8.dll",
                "AF568A89B6D0D4F69EC690CF1D443539CB15AFE197B96AC3FC5BF0EC0A56D141"),
            new Game("kw", "Kane's Wrath", "1.3", "24810",
                "Command and Conquer 3 - Kane's Wrath", @"RetailExe\1.3\cnc3ep1.dat", "dinput8.dll",
                "1716C954AB80CF05752F4A4A467D34313A95A55A408718270F96382E330572F3")
        };

        public readonly string Id, Title, Version, SteamId, Folder, RelativeExe, Adapter, Sha256;
        public const string Settings = "SageFramePacer.ini";
        public const string Module = "SageFramePacer.Runtime.dll";
        public const string Log = "SageFramePacer.log";
        public const string Metrics = "SageFramePacer.csv";

        Game(string id, string title, string version, string steamId, string folder,
             string relativeExe, string adapter, string hash)
        {
            Id = id; Title = title; Version = version; SteamId = steamId; Folder = folder;
            RelativeExe = relativeExe; Adapter = adapter; Sha256 = hash;
        }

        public static string Hash(byte[] data)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
        }

        public bool Matches(string path, byte[] file)
        {
            return string.Equals(Path.GetFileName(path), Path.GetFileName(RelativeExe),
                                 StringComparison.OrdinalIgnoreCase) && Hash(file) == Sha256;
        }

        public static Game ById(string id)
        {
            foreach (Game game in All)
                if (string.Equals(id, game.Id, StringComparison.OrdinalIgnoreCase)) return game;
            throw new ArgumentException("Choose a game (ra3, uprising, tw or kw).");
        }
    }

    internal sealed class Options
    {
        public const string Header = "; SageFramePacer 1";
        public readonly Game Game;
        public readonly int Cap;
        public readonly bool Stats;

        Options(Game game, int cap, bool stats)
        {
            Game = game; Cap = cap; Stats = stats;
        }

        internal static string Value(string[] lines, string key)
        {
            foreach (string line in lines)
            {
                int split = line.IndexOf('=');
                if (split > 0 && line.Substring(0, split).Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                    return line.Substring(split + 1).Trim();
            }
            return "";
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
            return new Options(Game.ById(Value(lines, "Game")), FrameRate.Parse(Value(lines, "FPS")),
                               Value(lines, "Stats") == "1");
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
