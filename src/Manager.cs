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
                output.WriteLine("SageFramePacer --game GAME [--dir FOLDER] --fps 30..1000|Unlimited [--stats]");
                output.WriteLine("SageFramePacer --game GAME [--dir FOLDER] --verify|--remove");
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
                        }
                        catch (Exception error) { status = error.Message; }
                    }
                    output.WriteLine("{0}\t{1}\t{2}\t{3}", item.Id, item.Version, status, root);
                }
                return 0;
            }

            string id = null, folder = null, fps = null;
            bool stats = false, remove = false, verify = false;
            for (int i = 0; i < args.Length; i++)
            {
                string flag = args[i];
                if (flag == "--stats" && !stats) stats = true;
                else if (flag == "--remove" && !remove) remove = true;
                else if (flag == "--verify" && !verify) verify = true;
                else if (flag == "--game" && id == null && i + 1 < args.Length) id = args[++i];
                else if (flag == "--dir" && folder == null && i + 1 < args.Length) folder = args[++i];
                else if (flag == "--fps" && fps == null && i + 1 < args.Length) fps = args[++i];
                else throw new ArgumentException("Invalid or repeated option " + flag + ". See --help.");
            }
            if ((remove ? 1 : 0) + (verify ? 1 : 0) + (fps != null ? 1 : 0) != 1 || (fps == null && stats))
                throw new ArgumentException("Use exactly one of --fps, --verify or --remove. See --help.");

            Game game = Game.ById(id);
            var target = new Installation(game, folder ?? Steam.Find(game, Steam.Libraries()));
            if (verify)
            {
                target.Verify();
                InstallState state = target.Inspect();
                if (state.Conflict != null) throw new IOException(state.Conflict);
                if (state.NeedsRepair) throw new InvalidDataException(InstallState.RepairMessage);
                output.WriteLine("{0} {1} verified. {2}", game.Title, game.Version,
                    state.Installed ? "FPS = " + FrameRate.Format(state.Cap) : "Stock");
            }
            else if (remove)
            {
                target.Restore();
                output.WriteLine("{0} restored.", game.Title);
            }
            else
            {
                int cap = FrameRate.Parse(fps);
                target.Apply(cap, stats);
                output.WriteLine("{0} FPS = {1}. Applied to this installation.", game.Title, FrameRate.Format(cap));
            }
            return 0;
        }
    }
}
