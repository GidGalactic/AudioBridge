using Windows.Media.Control;

sealed record PlaybackState(string Title, string Artist, bool Playing, bool CanPlay, bool CanPause, bool CanPrevious, bool CanNext, bool CanSeek, double Position, double Duration);

sealed class PcMedia
{
    readonly Lazy<Task<GlobalSystemMediaTransportControlsSessionManager>> manager =
        new(async () => await GlobalSystemMediaTransportControlsSessionManager.RequestAsync());

    async Task<GlobalSystemMediaTransportControlsSession?> FindSession()
    {
        var sessions = await manager.Value;
        // Prefer the installed YouTube Music app when Chrome publishes a distinct session for it.
        return sessions.GetSessions().FirstOrDefault(session =>
            session.SourceAppUserModelId.Contains("youtube", StringComparison.OrdinalIgnoreCase) ||
            session.SourceAppUserModelId.Contains("cinhimbnkkghhklpknlkffjgod", StringComparison.OrdinalIgnoreCase))
            ?? sessions.GetCurrentSession();
    }

    public async Task<PlaybackState?> Read()
    {
        try
        {
            var session = await FindSession();
            if (session == null) return null;
            var info = session.GetPlaybackInfo();
            var properties = await session.TryGetMediaPropertiesAsync();
            var timeline = session.GetTimelineProperties();
            bool playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            double duration = Math.Max(0, (timeline.EndTime - timeline.StartTime).TotalSeconds);
            double position = (timeline.Position - timeline.StartTime).TotalSeconds;
            var elapsed = DateTimeOffset.UtcNow - timeline.LastUpdatedTime;
            if (playing && timeline.LastUpdatedTime != default && elapsed.TotalSeconds > 0)
                position += elapsed.TotalSeconds * (info.PlaybackRate ?? 1);
            return new PlaybackState(properties?.Title ?? "", properties?.Artist ?? "",
                playing, info.Controls.IsPlayEnabled, info.Controls.IsPauseEnabled,
                info.Controls.IsPreviousEnabled, info.Controls.IsNextEnabled,
                info.Controls.IsPlaybackPositionEnabled && duration > 0,
                Math.Clamp(position, 0, duration), duration);
        }
        catch (Exception)
        {
            // The media application can close or replace its Windows session mid-request.
            return null;
        }
    }

    public async Task<bool> Run(string action, double? position = null)
    {
        try
        {
            var session = await FindSession();
            if (session == null) return false;
            var info = session.GetPlaybackInfo();
            switch (action)
            {
                case "media-play":
                    return info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing ||
                        info.Controls.IsPlayEnabled && await session.TryPlayAsync();
                case "media-pause":
                    return info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused ||
                        info.Controls.IsPauseEnabled && await session.TryPauseAsync();
                case "media-previous":
                    return info.Controls.IsPreviousEnabled && await session.TrySkipPreviousAsync();
                case "media-next":
                    return info.Controls.IsNextEnabled && await session.TrySkipNextAsync();
                case "media-seek" when info.Controls.IsPlaybackPositionEnabled &&
                    position is double seconds && double.IsFinite(seconds) && seconds >= 0:
                    var timeline = session.GetTimelineProperties();
                    var duration = (timeline.EndTime - timeline.StartTime).TotalSeconds;
                    if (duration <= 0 || seconds > duration) return false;
                    return await session.TryChangePlaybackPositionAsync(
                        (timeline.StartTime + TimeSpan.FromSeconds(seconds)).Ticks);
                default:
                    return false;
            }
        }
        catch (Exception) { return false; }
    }
}
