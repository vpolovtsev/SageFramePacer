// SageFramePacer, 2026. GPL-3.0-or-later.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SageFramePacer
{
    internal static class Manager
    {
        [DllImport("kernel32.dll")] static extern bool AttachConsole(int process);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0)
            {
                AttachConsole(-1);
                try { return Run(args, Console.Out); }
                catch (Exception error)
                {
                    Console.Error.WriteLine("SageFramePacer: " + error.Message);
                    return 1;
                }
            }

            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainWindow());
            return 0;
        }

        internal static int Run(string[] args, TextWriter output)
        {
            if (args.Length == 1 && args[0] == "--version")
            {
                output.WriteLine("SageFramePacer " + Release.Version);
                return 0;
            }
            if (args.Length == 1 && (args[0] == "--help" || args[0] == "/?"))
            {
                output.WriteLine("SageFramePacer --list | --version");
                output.WriteLine("SageFramePacer --game GAME [--dir FOLDER] [--fps 30..1000|Unlimited] [--zoom 1|1.25|1.5] [--stats] [--laa|--no-laa] [--steam-p2p|--no-steam-p2p]");
                output.WriteLine("SageFramePacer --game GAME [--dir FOLDER] --verify|--remove");
                output.WriteLine("Set --fps, --zoom or both. Zoom changes the single-player camera limit.");
                output.WriteLine("GAME is ra3, uprising, tw or kw. Omit --dir to find the Steam install.");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--list")
            {
                var libraries = Steam.Libraries();
                foreach (Game item in Game.All)
                {
                    string root = Steam.Find(item, libraries);
                    string status = "Not found";
                    if (root != "")
                    {
                        try
                        {
                            var installation = new Installation(item, root);
                            installation.Verify();
                            var state = installation.Inspect();
                            status = state.Conflict ?? (state.NeedsRepair ? "Repair needed" : state.Installed ? FrameRate.Format(state.Cap) : "Stock");
                            if (state.Conflict == null) status += FormatTags(state);
                        }
                        catch (Exception error) { status = error.Message; }
                    }
                    output.WriteLine("{0}\t{1}\t{2}\t{3}", item.Id, item.Version, status, root);
                }
                return 0;
            }

            string id = null, folder = null, fps = null, zoom = null;
            bool stats = false, remove = false, verify = false, enableLaa = false, disableLaa = false;
            bool enableP2P = false, disableP2P = false;
            for (int i = 0; i < args.Length; i++)
            {
                string flag = args[i];
                if (flag == "--stats" && !stats) stats = true;
                else if (flag == "--laa" && !enableLaa && !disableLaa) enableLaa = true;
                else if (flag == "--no-laa" && !disableLaa && !enableLaa) disableLaa = true;
                else if (flag == "--steam-p2p" && !enableP2P && !disableP2P) enableP2P = true;
                else if (flag == "--no-steam-p2p" && !disableP2P && !enableP2P) disableP2P = true;
                else if (flag == "--remove" && !remove) remove = true;
                else if (flag == "--verify" && !verify) verify = true;
                else if (flag == "--game" && id == null && i + 1 < args.Length) id = args[++i];
                else if (flag == "--dir" && folder == null && i + 1 < args.Length) folder = args[++i];
                else if (flag == "--fps" && fps == null && i + 1 < args.Length) fps = args[++i];
                else if (flag == "--zoom" && zoom == null && i + 1 < args.Length) zoom = args[++i];
                else throw new ArgumentException("Invalid or repeated option " + flag + ". See --help.");
            }
            bool edit = fps != null || zoom != null;
            if ((remove ? 1 : 0) + (verify ? 1 : 0) + (edit ? 1 : 0) != 1 ||
                (!edit && (stats || enableLaa || disableLaa || enableP2P || disableP2P)))
                throw new ArgumentException("Use --fps and/or --zoom, --verify, or --remove. See --help.");

            Game game = Game.ById(id);
            var target = new Installation(game, folder ?? Steam.Find(game, Steam.Libraries()));
            if (verify)
            {
                target.Verify();
                InstallState state = target.Inspect();
                if (state.Conflict != null) throw new IOException(state.Conflict);
                if (state.NeedsRepair) throw new InvalidDataException(InstallState.RepairMessage);
                output.WriteLine("{0} {1} verified. {2}{3}", game.Title, game.Version,
                    state.Installed ? "FPS = " + FrameRate.Format(state.Cap) : "Stock",
                    FormatTags(state));
            }
            else if (remove)
            {
                target.Restore();
                output.WriteLine("{0} restored.", game.Title);
            }
            else
            {
                int? cap = fps == null ? (int?)null : FrameRate.Parse(fps);
                float? limit = zoom == null ? (float?)null : CameraZoom.Parse(zoom);
                bool? record = fps == null && !stats ? (bool?)null : stats;
                bool? laa = enableLaa ? (bool?)true : disableLaa ? (bool?)false : null;
                bool? p2p = enableP2P ? (bool?)true : disableP2P ? (bool?)false : null;
                target.Apply(cap, record, laa, p2p, limit);
                var updated = target.Inspect();
                output.WriteLine("{0} FPS = {1}{2}. Applied to this installation.", game.Title, FrameRate.Format(updated.Cap),
                    FormatTags(updated));
            }
            return 0;
        }

        static string FormatTags(InstallState state)
        {
            var tags = new System.Collections.Generic.List<string>();
            if (state.LargeAddressAware) tags.Add("4GB LAA");
            if (state.SteamP2P) tags.Add("Steam P2P");
            if (state.Zoom != CameraZoom.Original) tags.Add(CameraZoom.Format(state.Zoom) + "x zoom");
            return tags.Count == 0 ? "" : " (" + string.Join(", ", tags) + ")";
        }
    }
}
