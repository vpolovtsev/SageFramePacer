// SageFramePacer, 2026. GPL-3.0-or-later.
using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace SageFramePacer
{
    internal sealed class MainWindow : Form
    {
        static readonly Color Navy = Color.FromArgb(21, 36, 55), Ink = Color.FromArgb(26, 43, 64);
        static readonly Color Muted = Color.FromArgb(76, 95, 118), Blue = Color.FromArgb(15, 95, 193);
        static readonly Color Good = Color.FromArgb(0, 111, 81), Error = Color.FromArgb(169, 50, 25);
        readonly string[] folders = new string[Game.All.Length];
        readonly Button[] tabs = new Button[Game.All.Length];
        readonly Label title, version, result, summary;
        readonly TextBox folder;
        readonly ComboBox rate, zoom;
        readonly Button apply, restore;
        readonly CheckBox stats, laa, steamP2p;
        int current;
        Game Selected { get { return Game.All[current]; } }

        public MainWindow()
        {
            SuspendLayout();
            Text = "Sage Frame Pacer   " + Release.Version;
            ClientSize = new Size(788, 552);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Color.White;
            ForeColor = Ink;
            Font = new Font("Segoe UI", 10);
            var rail = new Panel { BackColor = Navy, Location = Point.Empty, Size = new Size(244, 552) };
            Controls.Add(rail);
            AddText(rail, "SAGE", 22, 19, 198, 21, 10, Color.FromArgb(129, 214, 235), true);
            AddText(rail, "Frame Pacer", 20, 38, 218, 38, 19, Color.White, true);
            AddText(rail, "SELECT A GAME", 22, 105, 200, 22, 9, Color.FromArgb(168, 188, 211), true);
            string[] libraries = Steam.Libraries();
            int initial = -1;
            for (int i = 0; i < Game.All.Length; i++)
            {
                int index = i;
                Game game = Game.All[i];
                folders[i] = Steam.Find(game, libraries);
                if (initial < 0 && folders[i] != "") initial = i;
                Button tab = AddButton(rail, game.Title, 12, 136 + i * 54, 220, 48, Navy, Color.White);
                tab.TextAlign = ContentAlignment.MiddleLeft;
                tab.Padding = new Padding(8, 0, 0, 0);
                tab.Click += delegate { ShowGame(index); };
                tabs[i] = tab;
            }
            AddText(rail, "Settings are saved\r\nseparately for each game.", 22, 473, 206, 54, 10,
                    Color.FromArgb(188, 202, 220), false);

            title = AddText(this, "", 273, 23, 493, 37, 18, Ink, true);
            version = AddText(this, "", 276, 61, 480, 26, 10, Muted, false);
            AddText(this, "Game folder", 276, 106, 255, 24, 10, Ink, true);
            folder = new TextBox { ReadOnly = true, BackColor = Color.White, AccessibleName = "Game folder",
                                   Multiline = true, WordWrap = true, Font = new Font("Segoe UI", 9),
                                   ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle };
            Place(this, folder, 278, 130, 373, 42);
            Button browse = AddButton(this, "Browse...", 661, 130, 99, 42, Color.FromArgb(231, 238, 248), Ink);
            browse.Click += Browse;

            AddText(this, "Frame rate cap", 276, 186, 220, 23, 10, Ink, true);
            rate = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, AccessibleName = "Frame rate cap",
                                  MaxDropDownItems = 13, Font = new Font("Segoe UI", 12), MaxLength = 12 };
            rate.Items.AddRange(new object[] { "30", "60", "75", "90", "100", "120", "144", "165", "180", "240", "360", "480", "Unlimited" });
            Place(this, rate, 278, 214, 210, 34);
            AddText(this, "30–1000 FPS or Unlimited", 276, 248, 224, 23, 9, Muted, false);

            AddText(this, "Maximum zoom out", 517, 186, 242, 23, 10, Ink, true);
            zoom = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Maximum zoom out",
                                  Font = new Font("Segoe UI", 12) };
            foreach (float factor in CameraZoom.Presets)
                zoom.Items.Add(CameraZoom.Format(factor) + "×" + (factor == CameraZoom.Original ? "  (original)" : ""));
            Place(this, zoom, 519, 214, 241, 34);
            AddText(this, "Single-player only", 517, 248, 240, 23, 9, Muted, false);

            stats = new CheckBox { Text = "Record frame rate and game timing to CSV", ForeColor = Ink };
            Place(this, stats, 278, 279, 478, 28);
            laa = new CheckBox { Text = "Enable 4 GB memory patch (LAA changes the game EXE)", ForeColor = Ink };
            Place(this, laa, 278, 308, 484, 28);
            steamP2p = new CheckBox { Text = "Enable Steam Friends P2P matchmaking (Network/LAN)", ForeColor = Ink };
            Place(this, steamP2p, 278, 337, 484, 28);
            summary = AddText(this, "", 276, 372, 482, 30, 10, Ink, true);
            result = AddText(this, "", 276, 402, 484, 68, 10, Muted, false);
            restore = AddButton(this, "Restore original", 278, 482, 167, 42, Color.FromArgb(231, 238, 248), Ink);
            apply = AddButton(this, "Apply settings", 566, 482, 194, 42, Blue, Color.White);
            restore.Visible = false;
            restore.Click += delegate { Save(true); };
            apply.Click += delegate { Save(false); };
            rate.TextChanged += delegate { ValidateRate(); };
            apply.EnabledChanged += delegate {
                apply.BackColor = apply.Enabled ? Blue : Color.FromArgb(225, 231, 240);
                apply.ForeColor = apply.Enabled ? Color.White : Muted;
            };
            ResumeLayout(false);
            ShowGame(Math.Max(initial, 0));
        }

        static void Place(Control parent, Control c, int x, int y, int w, int h)
        {
            c.Bounds = new Rectangle(x, y, w, h);
            parent.Controls.Add(c);
        }

        static Label AddText(Control parent, string text, int x, int y, int w, int h, float size, Color color, bool bold)
        {
            var label = new Label { AutoSize = false, Text = text, ForeColor = color, UseMnemonic = false,
                Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular) };
            Place(parent, label, x, y, w, h);
            return label;
        }

        static Button AddButton(Control parent, string text, int x, int y, int w, int h, Color background, Color foreground)
        {
            var button = new Button { FlatStyle = FlatStyle.Flat, Text = text, ForeColor = foreground,
                BackColor = background, Font = new Font("Segoe UI", 10, FontStyle.Bold), Cursor = Cursors.Hand };
            button.FlatAppearance.BorderSize = 0;
            Place(parent, button, x, y, w, h);
            return button;
        }

        void Browse(object sender, EventArgs e)
        {
            using (var picker = new FolderBrowserDialog())
            {
                picker.Description = "Choose the " + Selected.Title + " folder containing " + Selected.RelativeExe;
                picker.ShowNewFolderButton = false;
                if (Directory.Exists(folder.Text)) picker.SelectedPath = folder.Text;
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                folders[current] = picker.SelectedPath;
                ShowGame(current);
            }
        }

        void ShowGame(int index)
        {
            current = index;
            foreach (Button tab in tabs) tab.BackColor = Navy;
            tabs[current].BackColor = Blue;
            title.Text = Selected.Title;
            version.Text = "Steam  /  " + Selected.Version + (Selected.HasMultiplayer
                ? "     ·     Multiplayer & single-player"
                : "     ·     Single-player");
            folder.Text = folders[index];
            folder.SelectionStart = 0;
            folder.ScrollToCaret();
            rate.Enabled = zoom.Enabled = stats.Enabled = laa.Enabled = steamP2p.Enabled = restore.Enabled = apply.Enabled = false;
            restore.Visible = false;
            apply.Text = "Apply settings";
            rate.Text = "60";
            zoom.SelectedIndex = 0;
            stats.Checked = false;
            laa.Checked = false;
            steamP2p.Checked = false;
            steamP2p.Text = Selected.HasMultiplayer
                ? "Enable Steam Friends P2P matchmaking (Network/LAN)"
                : "Steam P2P matchmaking unavailable (single-player only)";
            summary.Text = "Game folder needed";
            summary.ForeColor = Ink;
            result.ForeColor = Muted;
            result.Text = "Browse to the game folder containing " + Selected.RelativeExe + ".";
            if (folder.Text == "") return;
            try
            {
                var install = new Installation(Selected, folder.Text);
                var state = install.Inspect();
                if (!state.CanApply) throw new IOException(state.Conflict);
                restore.Visible = restore.Enabled = state.Installed;
                install.Verify();
                rate.Enabled = zoom.Enabled = stats.Enabled = laa.Enabled = true;
                steamP2p.Enabled = Selected.HasMultiplayer;
                rate.Text = FrameRate.Format(state.Cap);
                zoom.SelectedIndex = Array.IndexOf(CameraZoom.Presets, state.Zoom);
                stats.Checked = state.Stats;
                laa.Checked = state.LargeAddressAware;
                steamP2p.Checked = Selected.HasMultiplayer && state.SteamP2P;
                apply.Text = state.Installed ? "Save changes" : "Apply settings";
                summary.ForeColor = state.Installed ? Good : Ink;
                summary.Text = (state.Installed
                    ? "Installed   /   " + (state.Cap == 0 ? "Unlimited" : rate.Text + " FPS")
                    : "Original game timing")
                    + (state.Zoom != CameraZoom.Original ? "   ·   " + CameraZoom.Format(state.Zoom) + "× zoom" : "")
                    + (state.LargeAddressAware ? "   ·   4 GB LAA" : "")
                    + (state.SteamP2P ? "   ·   Steam P2P" : "");
                result.Text = state.Installed
                    ? "You can change the cap and zoom during play. Scroll out in a single-player game to use the extra range."
                    : "Close the game to install. Start it normally afterward. VSync or a driver cap can still limit FPS.";
                if (state.NeedsRepair)
                {
                    apply.Text = "Repair";
                    summary.Text = "Repair needed";
                    summary.ForeColor = Error;
                    result.Text = InstallState.RepairMessage;
                }
                ValidateRate();
            }
            catch (Exception e) { ShowError(e); }
        }

        void ValidateRate()
        {
            try
            {
                FrameRate.Parse(rate.Text);
                apply.Enabled = rate.Enabled;
            }
            catch (ArgumentException) { apply.Enabled = false; }
        }

        void ShowError(Exception error)
        {
            summary.Text = "Check this installation";
            summary.ForeColor = Error;
            result.ForeColor = Ink;
            result.Text = error.Message;
        }

        void Save(bool remove)
        {
            try
            {
                var install = new Installation(Selected, folder.Text);
                if (remove) install.Restore();
                else install.Apply(FrameRate.Parse(rate.Text), stats.Checked, laa.Checked,
                                   Selected.HasMultiplayer && steamP2p.Checked, CameraZoom.Presets[zoom.SelectedIndex]);
                ShowGame(current);
                result.Text = remove ? "The patch has been removed. Launch the game as usual."
                                     : "Saved. Use the mouse wheel in a single-player game to zoom in or out within the new range.";
                result.ForeColor = Good;
            }
            catch (Exception e) { ShowError(e); }
        }
    }
}
