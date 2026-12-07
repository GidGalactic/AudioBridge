using System.Drawing.Imaging;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using QRCoder;

sealed partial class Bridge
{
    PhoneRemote? phoneRemote;
    bool openingPhoneRemote;

    async void OpenPhoneRemote()
    {
        if (openingPhoneRemote) return;
        openingPhoneRemote = true;
        try
        {
            phoneRemote ??= await PhoneRemote.Start(this, ReadRemoteState, ApplyRemoteCommand);
            var remote = phoneRemote;
            string url = remote.NewPairingLink();
            using var dialog = new Form
            {
                Text = "AudioBridge phone remote", ClientSize = new Size(435, 410), StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false
            };
            using var code = QRCodeGenerator.GenerateQrCode(url, QRCodeGenerator.ECCLevel.M);
            var qr = new PngByteQRCode(code);
            using var stream = new MemoryStream(qr.GetGraphic(6));
            using var bitmap = new Bitmap(stream);
            var instructions = new Label
            {
                Text = "Connect your phone to the same network, then scan this code.\nThe code expires in five minutes and pairs one phone.",
                AutoSize = false, Height = 61, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleCenter
            };
            var picture = new PictureBox { Image = bitmap, Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 73, Padding = new Padding(10, 3, 10, 3) };
            buttons.Controls.Add(Btn("Copy pairing link", () => Clipboard.SetText(url)));
            buttons.Controls.Add(Btn("Turn off remote", () => { DisconnectPhone(); dialog.Close(); }));
            var paired = new Label { Dock = DockStyle.Bottom, Height = 28, TextAlign = ContentAlignment.MiddleCenter };
            using var refresh = new System.Windows.Forms.Timer { Interval = 400 };
            void UpdateStatus() => paired.Text = remote.IsPaired ? "Phone paired" : "Waiting for a phone";
            refresh.Tick += (_, _) => UpdateStatus();
            UpdateStatus();
            refresh.Start();
            dialog.Controls.AddRange([picture, paired, buttons, instructions]);
            dialog.BackColor = BackColor;
            ApplyTheme(dialog);
            dialog.ShowDialog(this);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Phone remote", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { openingPhoneRemote = false; }
    }

    void DisconnectPhone()
    {
        var remote = phoneRemote;
        phoneRemote = null;
        remote?.Stop();
    }

    object ReadRemoteState() => new
    {
        volumes = gains.Select(gain => gain.Value).ToArray(),
        levels = engine?.Peaks.ToArray() ?? new float[3],
        running = engine != null && !busy,
        muted = engine?.MasterMute ?? false,
        clips = cfg.Clips.Select(clip => new { id = RemoteClipId(clip.Path), name = clip.Name }).ToArray()
    };

    static string RemoteClipId(string path) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path)));

    bool ApplyRemoteCommand(RemoteCommand command)
    {
        switch (command.Action)
        {
            case "volume" when command.Channel is >= 0 and < 3 && command.Value is >= 0 and <= 150:
                gains[command.Channel.Value].Value = command.Value.Value;
                Save();
                return true;
            case "mute" when engine != null && command.Muted.HasValue:
                engine.MasterMute = command.Muted.Value;
                status.Text = engine.MasterMute ? "Master muted" : "Running";
                return true;
            case "play" when engine != null && !busy:
                var clip = cfg.Clips.Find(item => RemoteClipId(item.Path) == command.Clip);
                if (clip == null) return false;
                engine.Trigger(clip);
                return true;
            case "stop" when engine != null:
                engine.StopClips();
                return true;
            default:
                return false;
        }
    }
}

sealed record RemoteCommand(string? Action, int? Channel, int? Value, bool? Muted, string? Clip, double? Position);
sealed record PairRequest(string? Code);

sealed class PhoneRemote
{
    const int Port = 47835;
    readonly WebApplication server;
    readonly IPAddress host;
    readonly IPAddress mask;
    readonly object gate = new();
    string? code;
    DateTimeOffset expires;
    string? token;

    PhoneRemote(WebApplication server, IPAddress host, IPAddress mask)
    {
        this.server = server;
        this.host = host;
        this.mask = mask;
    }

    public bool IsPaired { get { lock (gate) return token != null; } }

    public string NewPairingLink()
    {
        lock (gate)
        {
            code = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            expires = DateTimeOffset.UtcNow.AddMinutes(5);
            return $"http://{host}:{Port}/#pair={code}";
        }
    }

    bool IsLocal(IPAddress? address)
    {
        if (address?.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] local = host.GetAddressBytes(), remote = address.GetAddressBytes(), subnet = mask.GetAddressBytes();
        for (int i = 0; i < local.Length; i++)
            if ((local[i] & subnet[i]) != (remote[i] & subnet[i])) return false;
        return true;
    }

    static (IPAddress, IPAddress) FindLan()
    {
        var adapters = NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.OperationalStatus == OperationalStatus.Up &&
                nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
            .OrderBy(nic => nic.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase));
        foreach (var adapter in adapters)
        {
            var properties = adapter.GetIPProperties();
            if (!properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)) continue;
            foreach (var entry in properties.UnicastAddresses)
            {
                byte[] bytes = entry.Address.GetAddressBytes();
                bool lan = bytes.Length == 4 && (bytes[0] == 10 ||
                    bytes[0] == 172 && bytes[1] is >= 16 and <= 31 || bytes[0] == 192 && bytes[1] == 168);
                if (lan && entry.PrefixLength >= 16) return (entry.Address, entry.IPv4Mask);
            }
        }
        throw new InvalidOperationException("Connect this PC to your local Wi-Fi or Ethernet first.");
    }

    static bool SameSecret(string? first, string? second) =>
        first != null && second != null && CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(first), System.Text.Encoding.UTF8.GetBytes(second));

    public static async Task<PhoneRemote> Start(Bridge bridge, Func<object> read, Func<RemoteCommand, bool> command)
    {
        var (host, mask) = FindLan();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(host, Port);
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 2048;
            options.Limits.MaxConcurrentConnections = 16;
        });
        var server = builder.Build();
        var remote = new PhoneRemote(server, host, mask);
        using var resource = typeof(PhoneRemote).Assembly.GetManifestResourceStream("AudioBridge.PhoneRemote.html")
            ?? throw new InvalidOperationException("Phone remote page was not included in the build.");
        using var reader = new StreamReader(resource);
        string page = reader.ReadToEnd();
        server.Use(async (context, next) =>
        {
            if (!remote.IsLocal(context.Connection.RemoteIpAddress) ||
                context.Request.Host.Host != host.ToString() || context.Request.Host.Port != Port)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["Content-Security-Policy"] =
                "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'";
            if (context.Request.Path.StartsWithSegments("/api") && context.Request.Path != "/api/pair")
            {
                string bearer = context.Request.Headers.Authorization.ToString();
                lock (remote.gate)
                {
                    if (remote.token == null || !SameSecret(bearer, "Bearer " + remote.token))
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return;
                    }
                }
            }
            await next(context);
        });
        server.MapGet("/", () => Results.Content(page, "text/html; charset=utf-8"));
        server.MapPost("/api/pair", (PairRequest request) =>
        {
            lock (remote.gate)
            {
                if (DateTimeOffset.UtcNow > remote.expires || !SameSecret(request.Code, remote.code))
                    return Results.Unauthorized();
                remote.code = null;
                remote.token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                return Results.Ok(new { token = remote.token });
            }
        });
        var media = new PcMedia();
        server.MapGet("/api/media", async (CancellationToken _) => Results.Ok(new { playback = await media.Read() }));
        server.MapGet("/api/state", async (CancellationToken cancellationToken) =>
            Results.Ok(await bridge.InvokeAsync(read, cancellationToken)));
        server.MapPost("/api/command", async (RemoteCommand request, HttpContext context) =>
        {
            try
            {
                if (request.Action is "media-play" or "media-pause" or "media-previous" or "media-next" or "media-seek")
                    return await media.Run(request.Action, request.Position)
                        ? Results.NoContent() : Results.BadRequest("Windows media playback is unavailable.");
                return await bridge.InvokeAsync(() => command(request), context.RequestAborted)
                    ? Results.NoContent() : Results.BadRequest("The control is unavailable.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                return Results.BadRequest("AudioBridge could not apply that change.");
            }
        });
        try { await server.StartAsync(); }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
        return remote;
    }

    public void Stop()
    {
        lock (gate) { code = null; token = null; }
        _ = Task.Run(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await server.StopAsync(timeout.Token); }
            finally { await server.DisposeAsync(); }
        });
    }
}
