using System.Drawing.Drawing2D;
using NAudio.Wave;

sealed partial class Bridge
{
    readonly FlowLayoutPanel pads = new()
    {
        Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true, Padding = new Padding(20, 14, 20, 8)
    };
    readonly Label clipCount = new() { Dock = DockStyle.Bottom, Height = 30, TextAlign = ContentAlignment.MiddleLeft };
    readonly Label boardStatus = new() { AutoSize = true, Margin = new Padding(12, 9, 3, 3) };
    readonly Button boardEngine = new() { AutoSize = true };
    readonly ToolTip padTips = new();

    void BuildSoundboard(TabPage page)
    {
        var banner = new Panel { Dock = DockStyle.Top, Height = 118, Padding = new Padding(23, 13, 23, 12) };
        banner.Paint += (_, e) =>
        {
            using var gradient = new LinearGradientBrush(banner.ClientRectangle,
                Color.FromArgb(23, 77, 84), Color.FromArgb(45, 42, 92), 12f);
            e.Graphics.FillRectangle(gradient, banner.ClientRectangle);
        };
        var title = new Label
        {
            Text = "Soundboard", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Segoe UI Semibold", 26), BackColor = Color.Transparent
        };
        banner.Controls.Add(title);
        banner.Controls.Add(clipCount);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 57, Padding = new Padding(20, 9, 10, 0) };
        boardEngine.Click += async (_, _) => await ToggleEngine();
        footer.Controls.Add(boardEngine);
        footer.Controls.Add(Btn("Stop all sounds", () => engine?.StopClips()));
        footer.Controls.Add(boardStatus);
        page.Controls.Add(pads);
        page.Controls.Add(footer);
        page.Controls.Add(banner);
        page.HandleCreated += (_, _) =>
        {
            banner.BackColor = Color.FromArgb(25, 61, 80);
            title.BackColor = clipCount.BackColor = Color.Transparent;
        };
    }

    async Task ToggleEngine()
    {
        if (busy) return;
        if (engine == null) await Start();
        else
        {
            Stop();
            Save();
        }
        UpdateBoardStatus();
    }

    void UpdateBoardStatus()
    {
        boardEngine.Text = start.Text;
        boardEngine.Enabled = !busy;
        boardStatus.Text = status.Text;
    }

    void Reload()
    {
        pads.SuspendLayout();
        while (pads.Controls.Count > 0) pads.Controls[0].Dispose();
        int index = 0;
        foreach (var clip in cfg.Clips)
        {
            var pad = new SoundPad(clip.Name, clip.Key, index++);
            pad.Click += (_, _) => Trigger(clip);
            var options = new ContextMenuStrip { BackColor = Color.FromArgb(29, 39, 53), ForeColor = ForeColor };
            options.Items.Add("Preview in headphones", null, (_, _) => Trigger(clip, true));
            options.Items.Add("Edit sound…", null, (_, _) => EditSound(clip));
            options.Items.Add("Remove from board…", null, (_, _) => RemoveSound(clip));
            pad.ContextMenuStrip = options;
            pad.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.F2) return;
                e.Handled = true;
                EditSound(clip);
            };
            pad.Disposed += (_, _) => options.Dispose();
            padTips.SetToolTip(pad, $"{clip.Name} • {clip.Mode}\nClick to play. Right-click for options.");
            pads.Controls.Add(pad);
        }

        var add = new SoundPad("Add sounds", "", -1);
        add.Click += (_, _) => Import();
        pads.Controls.Add(add);
        clipCount.Text = $"{cfg.Clips.Count} {(cfg.Clips.Count == 1 ? "sound" : "sounds")}   ·   Click to play  /  Right-click for options";
        pads.ResumeLayout();
    }

    void EditSound(Clip clip)
    {
        using var dialog = new Form
        {
            Text = "Edit sound", ClientSize = new Size(435, 297), StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            BackColor = BackColor, ForeColor = ForeColor, Font = Font, ShowInTaskbar = false
        };
        var fields = Flow();
        var nameField = new TextBox { Text = clip.Name, Width = 360 };
        var shortcut = new TextBox { Text = clip.Key, Width = 360 };
        var playback = Combo();
        playback.Items.AddRange(["Once", "Toggle", "Loop"]);
        playback.SelectedItem = clip.Mode;
        var level = new NumericUpDown { Minimum = 0, Maximum = 150, Value = Math.Clamp(clip.Volume, 0, 150) };
        fields.Controls.AddRange([LabelFor("Name"), nameField, LabelFor("Global hotkey (e.g. Ctrl+Shift+F6)"),
            shortcut, LabelFor("Playback"), playback, LabelFor("Volume (%)"), level]);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42, FlowDirection = FlowDirection.RightToLeft };
        var save = new Button { Text = "Save", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.AddRange([save, cancel]);
        dialog.Controls.AddRange([fields, buttons]);
        dialog.AcceptButton = save;
        dialog.CancelButton = cancel;
        ApplyTheme(dialog);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (!string.IsNullOrWhiteSpace(nameField.Text)) clip.Name = nameField.Text.Trim();
        clip.Key = shortcut.Text.Trim();
        clip.Mode = playback.SelectedItem?.ToString() ?? "Once";
        clip.Volume = (int)level.Value;
        Save();
        Reload();
        RegisterKeys();
    }

    void RemoveSound(Clip clip)
    {
        if (MessageBox.Show(this, $"Remove {clip.Name} from the soundboard?", "Remove sound",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        engine?.StopClips();
        cfg.Clips.Remove(clip);
        Save();
        Reload();
        RegisterKeys();
    }
}

sealed class SoundPad : Button
{
    readonly string shortcut;
    readonly int accent;
    static readonly Color[] accents = [Color.Turquoise, Color.MediumPurple, Color.CornflowerBlue, Color.LightSalmon];

    public SoundPad(string name, string shortcut, int accent)
    {
        Text = name;
        this.shortcut = shortcut;
        this.accent = accent;
        Size = new Size(142, 131);
        Margin = new Padding(0, 0, 12, 12);
        FlatStyle = FlatStyle.Flat;
        Cursor = Cursors.Hand;
        AccessibleName = name;
        DoubleBuffered = true;
        MouseEnter += (_, _) => Invalidate();
        MouseLeave += (_, _) => Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var tile = new Rectangle(1, 1, Width - 3, Height - 3);
        bool hovered = ClientRectangle.Contains(PointToClient(MousePosition));
        Color glow = accent < 0 ? Color.FromArgb(124, 162, 181) : accents[accent % accents.Length];
        using var outline = new Pen(hovered || Focused ? glow : Color.FromArgb(71, 89, 108), 1.5f);
        if (accent < 0) outline.DashStyle = DashStyle.Dash;
        using var face = new LinearGradientBrush(tile, Color.FromArgb(33, 51, 66), Color.FromArgb(17, 22, 32), 75f);
        g.FillRoundedRectangle(face, tile, new Size(12, 12));
        g.DrawRoundedRectangle(outline, tile, new Size(12, 12));
        using var wave = new Pen(glow, 3) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float center = Width / 2f;
        if (accent < 0)
        {
            g.DrawLine(wave, center - 12, 48, center + 12, 48);
            g.DrawLine(wave, center, 36, center, 60);
        }
        else
        {
            int[] heights = [10, 22, 34, 48, 29, 40, 23, 12];
            for (int i = 0; i < heights.Length; i++)
            {
                float x = center + (i - 3.5f) * 9;
                g.DrawLine(wave, x, 47 - heights[i] / 2f, x, 47 + heights[i] / 2f);
            }
        }

        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(g, Text, Font, new Rectangle(7, 82, Width - 14, 24), Color.White, flags);
        if (shortcut.Length > 0)
            TextRenderer.DrawText(g, shortcut, Font, new Rectangle(7, 105, Width - 14, 20), Color.LightSteelBlue, flags);
    }
}
