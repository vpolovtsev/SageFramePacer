// SageFramePacer, 2026. GPL-3.0-or-later.
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace SageFramePacer
{
    internal static class Steam
    {
        internal static IEnumerable<string> ParseLibraries(IEnumerable<string> lines)
        {
            foreach (string line in lines)
            {
                var path = Regex.Match(line, "^\\s*\"path\"\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                if (path.Success) yield return path.Groups[1].Value.Replace(@"\\", @"\");
            }
        }

        public static string[] Libraries()
        {
            var paths = new List<string>();
            string steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (string.IsNullOrEmpty(steam))
                steam = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
            paths.Add(steam);
            string file = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
            try
            {
                if (File.Exists(file)) paths.AddRange(ParseLibraries(File.ReadLines(file)));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return paths.ToArray();
        }

        public static string Find(Game game, IEnumerable<string> libraries)
        {
            foreach (string library in libraries)
            {
                try
                {
                    string root = Path.Combine(library, @"steamapps\common", game.Folder);
                    if (File.Exists(Path.Combine(root, game.RelativeExe))) return Path.GetFullPath(root);
                }
                catch (ArgumentException) { }
                catch (NotSupportedException) { }
                catch (PathTooLongException) { }
            }
            return "";
        }
    }
}
