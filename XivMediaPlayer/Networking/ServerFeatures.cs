namespace XivMediaPlayer.Networking
{
    /// <summary>
    /// What this fork's own server (github.com/mrbjnb/XivMediaPlayer-Server) supports.
    /// It only has TVs and media sync; the features below are turned off in the plugin.
    /// </summary>
    internal static class ServerFeatures
    {
        public const string DefaultServerUrl = "https://xivmediaplayer-server.mrbjnluntit.workers.dev";

        // static readonly instead of const, so the guarded code does not raise "unreachable code" warnings.
        public static readonly bool Banners = false;
        public static readonly bool VenueSettings = false;
        public static readonly bool WatchPartyEvents = false;
        public static readonly bool DiscordLogin = false;
    }
}
