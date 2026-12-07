sealed partial class Bridge
{
    void BuildMediaTab(TabPage page)
    {
        var media = new PcMedia();
        var panel = Flow();
        var title = LabelFor("PC media");
        title.Font = new Font("Segoe UI Semibold", 23);
        var track = new Label { Width = 570, Height = 48, AutoEllipsis = true };
        var controls = new FlowLayoutPanel { AutoSize = true };
        var previous = new Button { Text = "\u23EE", AccessibleName = "Previous track", Width = 65, Height = 54 };
        var toggle = new Button { Text = "\u25B6", AccessibleName = "Play", Width = 85, Height = 54 };
        var next = new Button { Text = "\u23ED", AccessibleName = "Next track", Width = 65, Height = 54 };
        foreach (var button in new[] { previous, toggle, next })
            button.Font = new Font("Segoe UI Symbol", 17);
        var position = new ProgressBar { Width = 570, Maximum = 1000, Height = 8 };
        var time = LabelFor("");
        var feedback = LabelFor("");
        controls.Controls.AddRange([previous, toggle, next]);
        panel.Controls.AddRange([title, track, position, time, controls, feedback]);
        page.Controls.Add(panel);
        PlaybackState? current = null;
        bool busy = false;
        var refresh = new System.Windows.Forms.Timer { Interval = 1000 };
        page.Disposed += (_, _) => refresh.Dispose();
        refresh.Tick += async (_, _) => await UpdateMedia();
        page.VisibleChanged += async (_, _) =>
        {
            if (page.Visible) { refresh.Start(); await UpdateMedia(); }
            else refresh.Stop();
        };
        previous.Click += async (_, _) => await UpdateMedia("media-previous");
        next.Click += async (_, _) => await UpdateMedia("media-next");
        toggle.Click += async (_, _) => await UpdateMedia(current?.Playing == true ? "media-pause" : "media-play");
        position.MouseClick += async (_, e) =>
        {
            if (current?.CanSeek == true)
                await UpdateMedia("media-seek", current.Duration * Math.Clamp(e.X / (double)position.ClientSize.Width, 0, 1));
        };

        async Task UpdateMedia(string? action = null, double? seconds = null)
        {
            if (busy) return;
            busy = true;
            try
            {
                if (action != null)
                    feedback.Text = await media.Run(action, seconds) ? "" : "The current player did not accept that control.";
                current = await media.Read();
                if (page.IsDisposed) return;
                bool playing = current?.Playing == true;
                track.Text = current == null ? "Open YouTube Music and select a track."
                    : string.Join(" / ", new[] { current.Title, current.Artist }.Where(text => text.Length > 0));
                previous.Enabled = current?.CanPrevious == true;
                next.Enabled = current?.CanNext == true;
                toggle.Enabled = playing ? current?.CanPause == true : current?.CanPlay == true;
                toggle.Text = playing ? "\u2161" : "\u25B6";
                toggle.AccessibleName = playing ? "Pause" : "Play";
                position.Cursor = current?.CanSeek == true ? Cursors.Hand : Cursors.Default;
                position.Value = current is { Duration: > 0 } timeline
                    ? (int)Math.Clamp(timeline.Position / timeline.Duration * position.Maximum, 0, position.Maximum) : 0;
                time.Text = current is { Duration: > 0 } duration
                    ? $"{FormatTime(duration.Position)} / {FormatTime(duration.Duration)}" : "";
            }
            finally { busy = false; }
        }
    }

    static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(seconds);
        return $"{(int)time.TotalMinutes}:{time.Seconds:00}";
    }
}
