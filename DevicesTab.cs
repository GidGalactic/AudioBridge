using System.Diagnostics;
using NAudio.CoreAudioApi;

sealed partial class Bridge
{
    Label deviceStatus = null!;
    bool switchingDevices;

    void BuildDeviceTab(TabPage page)
    {
        var panel = Flow();
        var title = LabelFor("Audio devices");
        title.Font = new Font("Segoe UI Semibold", 23);
        deviceStatus = new Label
        {
            Text = "Select devices, then choose Apply devices.", AutoSize = true, MaximumSize = new Size(580, 0),
            Margin = new Padding(3, 10, 3, 8)
        };
        var commands = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        var apply = new Button { Text = "Apply devices", AutoSize = true };
        apply.Click += async (_, _) => await ApplyDeviceChoices(apply);
        commands.Controls.Add(apply);
        commands.Controls.Add(Btn("Refresh device list", () => PopulateDevices(true)));
        panel.Controls.AddRange([title, LabelFor("Microphone input"), mic,
            LabelFor("Mix output"), output, LabelFor("Headphones or speakers"), phones, commands, deviceStatus]);
        page.Controls.Add(panel);
    }

    void PopulateDevices(bool keepSelections)
    {
        string micId = keepSelections ? (mic.SelectedItem as Device)?.Id ?? cfg.Mic : cfg.Mic;
        string mixId = keepSelections ? (output.SelectedItem as Device)?.Id ?? cfg.Output : cfg.Output;
        string monitorId = keepSelections ? (phones.SelectedItem as Device)?.Id ?? cfg.Phones : cfg.Phones;
        FillDevices(mic, DataFlow.Capture, micId, false);
        FillDevices(output, DataFlow.Render, mixId, true);
        FillDevices(phones, DataFlow.Render, monitorId, false);
        if (keepSelections) deviceStatus.Text = "Device list refreshed. Choose Apply devices to save your selection.";
    }

    void FillDevices(ComboBox box, DataFlow flow, string desiredId, bool cable)
    {
        box.BeginUpdate();
        try
        {
            box.Items.Clear();
            foreach (var endpoint in devices.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                using (endpoint)
                    box.Items.Add(new Device(endpoint.ID, endpoint.FriendlyName));
            }
            var available = box.Items.Cast<Device>().ToArray();
            var preferred = available.FirstOrDefault(device => SameDevice(device.Id, desiredId));
            if (preferred == null && desiredId.Length == 0)
            {
                if (cable) preferred = available.FirstOrDefault(device => IsCablePlayback(device.Name));
                else
                {
                    using var endpoint = devices.HasDefaultAudioEndpoint(flow, Role.Multimedia)
                        ? devices.GetDefaultAudioEndpoint(flow, Role.Multimedia) : null;
                    preferred = available.FirstOrDefault(device => SameDevice(device.Id, endpoint?.ID));
                    if (preferred == null || IsCablePlayback(preferred.Name) || preferred.Name.Contains("CABLE Output", StringComparison.OrdinalIgnoreCase))
                        preferred = available.FirstOrDefault(device => !IsCablePlayback(device.Name) &&
                            !device.Name.Contains("CABLE Output", StringComparison.OrdinalIgnoreCase));
                }
            }
            box.SelectedItem = preferred;
        }
        finally { box.EndUpdate(); }
    }

    void RefreshApplications()
    {
        string selected = (app.SelectedItem as Proc)?.Name ?? cfg.App;
        app.Items.Clear();
        app.Items.Add(new Proc(0, "None"));
        foreach (var process in Process.GetProcesses().OrderBy(process => process.ProcessName))
        {
            using (process)
            {
                try
                {
                    if (process.Id != Environment.ProcessId && process.MainWindowHandle != IntPtr.Zero)
                        app.Items.Add(new Proc(process.Id, process.ProcessName, process.MainWindowTitle));
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        app.SelectedItem = app.Items.Cast<Proc>().FirstOrDefault(item => item.Name == selected) ?? app.Items[0];
    }

    static bool SameDevice(string? first, string? second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    (Device Mic, Device Mix, Device Monitor) ReadDeviceChoices()
    {
        if (mic.SelectedItem is not Device microphone ||
            output.SelectedItem is not Device mixOutput ||
            phones.SelectedItem is not Device monitor)
            throw new InvalidOperationException("Select a microphone, mix output, and headphone or speaker device on the Audio devices tab.");
        if (SameDevice(mixOutput.Id, monitor.Id) || IsCablePlayback(monitor.Name))
            throw new InvalidOperationException("Select separate devices for the mix output and headphones or speakers.");
        if (microphone.Name.Contains("CABLE Output", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a microphone input for AudioBridge. Use CABLE Output as the input in apps receiving the mix.");
        return (microphone, mixOutput, monitor);
    }

    bool ConfirmPlayback(Device mixOutput) => IsCablePlayback(mixOutput.Name) ||
        MessageBox.Show(this, "This mix output may play through speakers or headphones. Use headphones to avoid microphone feedback. Continue?",
            "Confirm mix output", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    void RememberDevices()
    {
        var (microphone, mixOutput, monitor) = ReadDeviceChoices();
        cfg.Mic = microphone.Id;
        cfg.Output = mixOutput.Id;
        cfg.Phones = monitor.Id;
    }

    async Task ApplyDeviceChoices(Button button)
    {
        if (busy || switchingDevices) return;
        switchingDevices = true;
        button.Enabled = false;
        try
        {
            var (microphone, mixOutput, monitor) = ReadDeviceChoices();
            if (engine == null)
            {
                RememberDevices();
                Save();
                deviceStatus.Text = "Devices saved. Start the engine from Mixer or Soundboard.";
                return;
            }
            if (SameDevice(microphone.Id, cfg.Mic) && SameDevice(mixOutput.Id, cfg.Output) && SameDevice(monitor.Id, cfg.Phones))
            {
                deviceStatus.Text = "These devices are already in use.";
                return;
            }
            if (!ConfirmPlayback(mixOutput)) return;

            bool wasMuted = engine.MasterMute;
            Stop();
            await Start(false);
            if (engine == null)
            {
                PopulateDevices(false);
                await Start(false);
                deviceStatus.Text = engine == null
                    ? "Couldn't start with the new or previous devices. Check the device connections."
                    : "Couldn't start with the new devices. Restored the previous devices.";
            }
            else deviceStatus.Text = "Devices applied. The mixer is running.";
            if (engine != null && wasMuted)
            {
                engine.MasterMute = true;
                status.Text = "Master muted";
            }
        }
        catch (InvalidOperationException ex) { deviceStatus.Text = ex.Message; }
        catch (IOException ex) { deviceStatus.Text = ex.Message; }
        catch (UnauthorizedAccessException ex) { deviceStatus.Text = ex.Message; }
        finally
        {
            switchingDevices = false;
            button.Enabled = true;
        }
    }
}
