using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using Dalamud.Bindings.ImGui;
using XivMediaPlayer.Networking;
using XivMediaPlayer.Networking.Models;
using MediaPlayerCore.YtDlp;

namespace XivMediaPlayer
{
    /// <summary>
    /// Live watch-together sync with this fork's own server (fork: NhaUwU).
    /// - A pasted link: everyone loads it paused; it starts by itself for everyone once all have loaded,
    ///   or when the host presses Play. Friends see "Waiting for everyone to load" on the TV;
    ///   only the host sees a status icon above each friend's head.
    /// - While playing: the host sends its position every 2 s. A friend more than 1 s off jumps a little ahead,
    ///   buffers paused and starts when the room gets there.
    /// Protocol: PROTOCOL.md in github.com/mrbjnb/XivMediaPlayer-Server.
    /// </summary>
    public sealed partial class Plugin
    {
        private const long RoomSyncJumpThresholdMs = 1000;
        private static readonly TimeSpan RoomSyncTickInterval = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan RoomSyncLoadTimeout = TimeSpan.FromSeconds(60);
        /// <summary>Not resolving and no stream for this long: the link failed here.</summary>
        private static readonly TimeSpan RoomSyncNoStreamTimeout = TimeSpan.FromSeconds(5);
        /// <summary>How long a held video may take to stand at the room's position before we report it loaded.</summary>
        private static readonly TimeSpan RoomSyncSettleTimeout = TimeSpan.FromSeconds(3);
        private const long RoomSyncRewatchMs = 5000;
        /// <summary>After a jump, VLC's clock needs a moment: no second jump this soon…</summary>
        private static readonly TimeSpan RoomSyncJumpPause = TimeSpan.FromSeconds(5);
        /// <summary>…unless the host's timeline itself moved by more than this (a real seek).</summary>
        private const long RoomSyncSeekDetectMs = 1500;
        /// <summary>After this many jumps in a row that did not land, play on and try only every so often.</summary>
        private const int RoomSyncJumpMaxMisses = 3;
        private static readonly TimeSpan RoomSyncJumpBackOff = TimeSpan.FromSeconds(30);
        /// <summary>Ahead by no more than this: only pause until the room gets there.</summary>
        private const long RoomSyncWaitOnlyMs = 10000;
        /// <summary>After a real skip back of the host, a friend further ahead than this jumps back too.</summary>
        private const long RoomSyncSkipBackWaitOnlyMs = 3000;
        /// <summary>No jump to a place this close to the end.</summary>
        private const long RoomSyncNoJumpBeforeEndMs = 15000;
        private static readonly TimeSpan RoomSyncJumpWaitLimit = TimeSpan.FromSeconds(15);
        /// <summary>A new landing may still look paused this long: VLC applies the Resume() that follows the seek a little later.</summary>
        private const long RoomSyncLandingStartGraceMs = 1500;
        /// <summary>When the room stops, a video with this little left is allowed to finish.</summary>
        private const long RoomSyncFinishMs = 3000;
        /// <summary>Icon height above the character, when the game gives no name tag position at all.</summary>
        private const float RoomSyncHeadIconHeight = 2.1f;
        /// <summary>Icon radius 11 + background 4 + a small gap: from the icon's centre to the top of the name.</summary>
        private const float RoomSyncHeadIconAboveName = 17f;
        /// <summary>The same from the bottom of the name tag, when the tag itself is hidden or not found.</summary>
        private const float RoomSyncHeadIconAboveTagBottom = 45f;

        private RoomSyncClient? _roomSync;
        private string _roomSyncServerUrl = string.Empty;
        private RoomSyncMessage? _roomState;
        private List<RoomSyncMember> _roomMembers = new();
        private int _roomMembersLoadId;
        /// <summary>The load we are still loading locally (0 = none).</summary>
        private int _roomPendingLoadId;
        private DateTime _roomPendingLoadSince;
        private DateTime? _roomNoStreamSince;
        /// <summary>Loaded and held, but not yet reported: waiting for the seek to settle (0 = none).</summary>
        private int _roomSettleLoadId;
        private DateTime _roomSettleSince;
        /// <summary>The last load we reported as loaded/failed.</summary>
        private int _roomReportedLoadId;
        /// <summary>Paused until the room's start time (state.AtServerMs).</summary>
        private bool _roomStartPending;
        /// <summary>We paused because of the room (not the user), so the room may start us again.</summary>
        private bool _roomPausedByRoom;
        private DateTime _roomLastTick = DateTime.MinValue;
        private string _roomLastMembersLog = string.Empty;
        /// <summary>Time of the last pause attempt while the room holds playback (the first one is HoldForRoom).</summary>
        private DateTime _roomHoldLastAttempt = DateTime.MinValue;
        private static readonly TimeSpan RoomSyncHoldRepeat = TimeSpan.FromMilliseconds(500);
        /// <summary>Load, phase and position of the one seek the repeated hold made (null = none yet).</summary>
        private (int LoadId, string Phase, long PositionMs)? _roomHoldSeekKey;

        /// <summary>A link this player pasted, until the room answers. Other room states are ignored meanwhile.</summary>
        private sealed class RoomOwnLoad
        {
            public string Key = string.Empty;
            public string Url = string.Empty;
            public string PlaylistJson = string.Empty;
            public long PositionMs;
            public bool BypassLock;
            public DateTime PastedAt;
            /// <summary>Null while there is no connection to send it on.</summary>
            public DateTime? SentAt;
            /// <summary>The room's load when we sent it: the answer is a newer one.</summary>
            public int AfterLoadId;
        }

        private RoomOwnLoad? _roomOwnLoad;
        private static readonly TimeSpan RoomSyncAnswerTimeout = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan RoomSyncResendWindow = TimeSpan.FromSeconds(60);

        private enum RoomSkipReason { Failed, Ended, Replaced }
        /// <summary>A load this player must not load again by itself (0 = none). A new load clears it.</summary>
        private int _roomSkipLoadId;
        private RoomSkipReason _roomSkipReason;
        /// <summary>The room's position when our video ended.</summary>
        private long _roomSkipEndedAtMs;

        /// <summary>Position of our own seek, until the server answers; older host updates must not pull us back.</summary>
        private long? _roomOwnSeekMs;
        private DateTime _roomOwnSeekAt;

        /// <summary>When the last jump was made, and after its wait, when playback started again.</summary>
        private DateTime _roomLastJumpAt;
        /// <summary>The host's timeline at the last check (null = none yet): a change of it is a skip.</summary>
        private long? _roomLastTimelineMs;
        /// <summary>The host's position at the last check (null = none yet): tells a skip from a video that stands still.</summary>
        private long? _roomLastPositionMs;
        /// <summary>The load the jump counting belongs to.</summary>
        private int _roomJumpCountLoadId;
        private int _roomJumpMisses;
        /// <summary>A jump whose result the next check has not looked at yet.</summary>
        private bool _roomJumpUnjudged;
        /// <summary>A jump that plays on while its real landing place is read (null = none). Then the wait, or done.</summary>
        private DateTime? _roomJumpLandingSince;
        private MediaPlayerCore.MediaObject? _roomJumpLandingStream;
        private int _roomJumpLandingLoadId;
        private string _roomJumpLandingHostId = string.Empty;
        private long _roomJumpLandingTimelineMs;
        private long _roomJumpLandingTargetMs;
        /// <summary>How far the last landing was short of its target: the next jump goes this much further.</summary>
        private long _roomJumpShortfallMs;
        /// <summary>Waiting paused for the room to reach this place (null = not waiting).</summary>
        private long? _roomJumpTargetMs;
        private MediaPlayerCore.MediaObject? _roomJumpStream;
        private int _roomJumpLoadId;
        private string _roomJumpHostId = string.Empty;
        private long _roomJumpTimelineMs;
        private DateTime _roomJumpSince;
        /// <summary>Next line in the sync log with a friend's difference to the room.</summary>
        private DateTime? _roomDiffLogAt;
        private int _roomDiffLogLoadId;
        /// <summary>The load we asked the state for again after the TVs arrived (once per load).</summary>
        private int _roomTvRequestLoadId;
        /// <summary>We sent Stop and the room is not idle yet for us.</summary>
        private DateTime? _roomStopSentAt;

        /// <summary>The room holds our loaded video paused: nothing may start it by itself.</summary>
        private volatile bool _roomHoldsPlayback;

        private bool IsRoomHost => _roomState != null
            && !string.IsNullOrEmpty(_roomState.HostOwnerId)
            && _roomState.HostOwnerId == _config.OwnerId;

        /// <summary>Friends (not the host) see the waiting screen on the TV while the room waits.</summary>
        private bool IsRoomWaitingScreenShown => _roomSync != null
            && _roomState != null
            && _roomState.Phase == "waiting"
            && !IsRoomHost
            && !string.IsNullOrEmpty(_roomState.Url);

        // ---------- sync debug log (Settings → Advanced; nothing goes to /xllog) ----------

        /// <summary>Applies the Sync debug log setting. Ticking it starts with an empty list, the version and the room state.</summary>
        public void ApplySyncDebugLog(bool fresh)
        {
            Diagnostics.SyncDebug.Enabled = _config.SyncDebugLog;
            if (!_config.SyncDebugLog || !fresh) return;
            Diagnostics.SyncDebug.Clear();
            Diagnostics.SyncDebug.Log($"Sync debug log started. Plugin version {_pluginVersion}.");
            var state = _roomState;
            if (_roomSync == null || state == null)
            {
                Diagnostics.SyncDebug.Log("Room: not connected or no room state yet.");
                return;
            }
            Diagnostics.SyncDebug.Log($"Room: connected {(_roomSync.IsConnected ? "yes" : "no")}, load {state.LoadId}, phase {state.Phase}, "
                + $"position {state.PositionMs} ms, host {(IsRoomHost ? "yes" : "no")}, members: {DescribeRoomMembers()}.");
        }

        /// <summary>Counts only: loading, ready, error, and how many members match a character nearby.</summary>
        private string DescribeRoomMembers()
        {
            int loading = 0, ready = 0, error = 0;
            var hashes = new HashSet<string>();
            foreach (var member in _roomMembers)
            {
                if (member.Status == "ready") ready++;
                else if (member.Status == "error") error++;
                else loading++;
                if (!string.IsNullOrEmpty(member.PlayerHash)) hashes.Add(member.PlayerHash);
            }
            int nearby = 0;
            try
            {
                var local = _objectTable[0];
                foreach (var obj in _objectTable)
                {
                    if (obj is not Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter pc) continue;
                    if (local != null && obj.Address == local.Address) continue;
                    if (hashes.Contains(ComputePlayerIdHash(pc.Name.TextValue, pc.CurrentWorld.RowId))) nearby++;
                }
            }
            catch
            {
                nearby = -1;
            }
            return $"{loading} loading, {ready} ready, {error} error, {nearby} match a character nearby";
        }

        // ---------- connection ----------

        private void UpdateRoomSync()
        {
            string? key = CurrentTvPlacement?.LocationKey ?? _lastLocationKey;
            if (string.IsNullOrEmpty(key) || !IsMediaSyncLocation(key)) key = null;
            string serverUrl = _config.ServerUrl ?? string.Empty;

            if (_roomOwnLoad != null && key != null && _roomOwnLoad.Key != key) _roomOwnLoad = null;
            if (_roomOwnLoad?.SentAt is { } sentAt && DateTime.UtcNow - sentAt > RoomSyncAnswerTimeout)
            {
                _pluginLog.Warning("[RoomSync] No answer to the shared link. Following the room.");
                _roomOwnLoad = null;
                RequestRoomSyncState();
            }

            if (_roomSync != null && (key == null || _roomSync.LocationKey != key || _roomSyncServerUrl != serverUrl))
            {
                DisconnectRoomSync();
            }

            if (_roomSync == null && key != null && !string.IsNullOrWhiteSpace(serverUrl))
            {
                string playerHash = GetLocalPlayerHash();
                if (string.IsNullOrEmpty(playerHash)) return; // character not loaded yet
                try
                {
                    _roomSync = new RoomSyncClient(serverUrl, key, _config.OwnerId, playerHash, _pluginLog);
                    _roomSyncServerUrl = serverUrl;
                }
                catch (Exception ex)
                {
                    _pluginLog.Warning(ex, "[RoomSync] Could not start the room connection.");
                    return;
                }
            }
            if (_roomSync == null)
            {
                _roomHoldsPlayback = false;
                return;
            }

            int handled = 0;
            while (handled++ < 50 && _roomSync != null && _roomSync.TryDequeue(out var message))
            {
                try
                {
                    HandleRoomSyncMessage(message);
                }
                catch (Exception ex)
                {
                    _pluginLog.Error(ex, $"[RoomSync] Failed to handle '{message.Type}'.");
                }
            }

            try
            {
                UpdateRoomPendingLoad();
                UpdateRoomSettle();
                UpdateRoomScheduledStart();
                UpdateRoomJumpLanding();
                UpdateRoomJumpWait();
                UpdateRoomStartLog();
                UpdateRoomDiffLog();
                UpdateRoomRepeatedHold();
                UpdateRoomHostTick();
            }
            catch (Exception ex)
            {
                _pluginLog.Error(ex, "[RoomSync] Update failed.");
            }
            RefreshRoomHold();
        }

        // ---------- the host's first 5 s after a start, in the sync log (only reads values) ----------

        private const long RoomStartLogEveryMs = 250;
        private const long RoomStartLogForMs = 5000;
        private MediaPlayerCore.MediaObject? _roomStartLogStream;
        private int _roomStartLogLoadId;
        private long _roomStartLogBeginTick;
        private long _roomStartLogNextTick;

        private void BeginRoomStartLog(MediaPlayerCore.MediaObject stream, int loadId)
        {
            if (!Diagnostics.SyncDebug.Enabled) return;
            _roomStartLogStream = stream;
            _roomStartLogLoadId = loadId;
            _roomStartLogBeginTick = Environment.TickCount64;
            _roomStartLogNextTick = _roomStartLogBeginTick;
        }

        private void UpdateRoomStartLog()
        {
            var stream = _roomStartLogStream;
            if (stream == null) return;
            long now = Environment.TickCount64;
            long since = now - _roomStartLogBeginTick;
            var state = _roomState;
            string? stopReason = null;
            if (!ReferenceEquals(stream, _mediaManager?.ActiveStream)) stopReason = "another stream";
            else if (state == null || state.LoadId != _roomStartLogLoadId) stopReason = "another load";
            else if (_isIntentionallyPaused || state.Phase != "playing") stopReason = "paused";
            // Resume() only queues the change: VLC still reports Paused for a moment after it.
            else if (since >= 1000 && stream.VlcState == LibVLCSharp.Shared.VLCState.Paused) stopReason = "paused";
            if (stopReason != null)
            {
                Diagnostics.SyncDebug.Log($"Start +{since} ms: log ended early ({stopReason}).");
                _roomStartLogStream = null;
                return;
            }
            if (now < _roomStartLogNextTick) return;
            _roomStartLogNextTick += RoomStartLogEveryMs;
            if (_roomStartLogNextTick < now) _roomStartLogNextTick = now + RoomStartLogEveryMs;
            Diagnostics.SyncDebug.Log($"Start +{since} ms: VLC {stream.VlcState}, position {stream.Time} ms, "
                + $"last time event {stream.TimeEventAgeMs} ms ago, buffering {stream.IsBuffering}.");
            if (since >= RoomStartLogForMs) _roomStartLogStream = null;
        }

        private void RefreshRoomHold()
        {
            var state = _roomState;
            // Never while loading: VLC has to start to show a first frame.
            _roomHoldsPlayback = _roomSync != null && state != null && _roomOwnLoad == null
                && _roomPendingLoadId != state.LoadId
                && IsLocalStreamFor(state)
                && (state.Phase == "waiting" || state.Phase == "paused"
                    || (state.Phase == "playing" && (_roomSync.SharedNowMs < state.AtServerMs || _roomJumpTargetMs != null)));
        }

        private void DisconnectRoomSync()
        {
            // Waiting for a jump: nothing will end it any more, so just play.
            if (_roomJumpTargetMs != null && _roomJumpStream == _mediaManager?.ActiveStream && !_isIntentionallyPaused)
            {
                _roomJumpStream?.Resume();
            }
            _roomJumpTargetMs = null;
            _roomJumpStream = null;
            _roomJumpLandingSince = null;
            _roomJumpLandingStream = null;
            _roomJumpCountLoadId = 0;
            _roomSync?.Dispose();
            _roomSync = null;
            _roomState = null;
            _roomMembers = new List<RoomSyncMember>();
            _roomMembersLoadId = 0;
            _roomPendingLoadId = 0;
            _roomSettleLoadId = 0;
            _roomReportedLoadId = 0;
            _roomStartPending = false;
            _roomPausedByRoom = false;
            _roomSkipLoadId = 0;
            _roomOwnSeekMs = null;
            _roomHoldsPlayback = false;
            _roomHoldSeekKey = null;
            _roomTvRequestLoadId = 0;
            _roomStopSentAt = null;
        }

        private string GetLocalPlayerHash()
        {
            if (_objectTable[0] is Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter pc)
            {
                return ComputePlayerIdHash(pc.Name.TextValue, pc.CurrentWorld.RowId);
            }
            return string.Empty;
        }

        /// <summary>Asks the server to send the room state again (replaces the old HTTP poll).</summary>
        private void RequestRoomSyncState()
        {
            _roomSync?.Send(new { type = "getState" });
        }

        // ---------- server → plugin ----------

        private void HandleRoomSyncMessage(RoomSyncMessage message)
        {
            switch (message.Type)
            {
                case "error":
                {
                    var own = _roomOwnLoad;
                    _roomStopSentAt = null; // a refused Stop: follow the room again
                    if (message.Code == "locked" || message.Code == "bad_request") _roomOwnLoad = null;
                    if (message.Code == "locked")
                    {
                        _isLocalDj = false;
                        _currentMediaOwnerId = string.Empty;
                        PrintErrorChat("[Media Player] Cannot share media: The TV in this room is locked by its owner.");
                        // A refused paste keeps playing for this player, even while it is still loading.
                        if (own != null) MarkLocalPlaybackSyncProtected(own.Url, requireStream: false);
                        else MarkLocalPlaybackSyncProtected(_lastStreamURL);
                        RequestRoomSyncState();
                    }
                    else
                    {
                        _pluginLog.Warning($"[RoomSync] Server error {message.Code}: {message.Message}");
                        if (own != null) RequestRoomSyncState();
                    }
                    return;
                }
                case "members":
                    if (_roomState != null && message.LoadId == _roomState.LoadId)
                    {
                        _roomMembers = message.Members ?? new List<RoomSyncMember>();
                        _roomMembersLoadId = message.LoadId;
                        if (Diagnostics.SyncDebug.Enabled)
                        {
                            string description = DescribeRoomMembers();
                            if (description != _roomLastMembersLog)
                            {
                                _roomLastMembersLog = description;
                                Diagnostics.SyncDebug.Log($"Members (load {message.LoadId}): {_roomMembers.Count} listed; {description}.");
                            }
                        }
                    }
                    return;
                case "welcome":
                case "state":
                    ApplyRoomState(message);
                    return;
            }
        }

        private static bool IsRoomLink(RoomSyncMessage state, string? url)
        {
            return !string.IsNullOrEmpty(url)
                && !string.IsNullOrEmpty(state.Url)
                && string.Equals(CleanUrl(url), CleanUrl(state.Url), StringComparison.Ordinal);
        }

        private bool IsLocalStreamFor(RoomSyncMessage state)
        {
            return _mediaManager?.ActiveStream != null && IsRoomLink(state, _lastStreamURL);
        }

        /// <summary>The room state, when Play/Pause/Seek on this screen should act on the room.</summary>
        private RoomSyncMessage? RoomControllingMyVideo()
        {
            var state = _roomState;
            if (_roomSync == null || !_roomSync.IsConnected || state == null || state.Phase == "idle" || _roomOwnLoad != null) return null;

            string? local = _isResolvingMedia ? _resolvingMediaUrl : _lastStreamURL;
            if (string.IsNullOrEmpty(local)) return _mediaManager?.ActiveStream == null ? state : null;
            return IsRoomLink(state, local) ? state : null;
        }

        private void SkipRoomLoad(int loadId, RoomSkipReason reason, long endedAtMs = 0)
        {
            _roomSkipLoadId = loadId;
            _roomSkipReason = reason;
            _roomSkipEndedAtMs = endedAtMs;
        }

        private bool IsAnswerTo(RoomOwnLoad own, RoomSyncMessage state)
        {
            return own.SentAt != null
                && state.HostOwnerId == _config.OwnerId
                && state.LoadId > own.AfterLoadId
                && IsRoomLink(state, own.Url);
        }

        private void ApplyRoomState(RoomSyncMessage state)
        {
            if (_roomSync == null) return;
            var previous = _roomState;
            bool welcome = state.Type == "welcome";
            if (welcome)
            {
                // A new connection: the server no longer knows what we told it.
                _roomReportedLoadId = 0;
                _roomSettleLoadId = 0;
            }

            if (_roomOwnLoad is { } own)
            {
                if (IsAnswerTo(own, state))
                {
                    _roomOwnLoad = null;
                }
                else if (welcome)
                {
                    // (Re)connected with our link still waiting to go out.
                    _roomState = state;
                    if (state.Phase == "idle" || state.HostOwnerId == _config.OwnerId
                        || DateTime.UtcNow - own.PastedAt < RoomSyncResendWindow)
                    {
                        SendRoomOwnLoad(own);
                        return;
                    }
                    _roomOwnLoad = null;
                    PrintChat("[Media Player] Your link was not shared: the room moved on while you were disconnected.");
                }
                else
                {
                    return;
                }
            }

            if (_roomStopSentAt is { } stoppedAt)
            {
                // Updates sent before the server saw our Stop must not start the video again.
                if (state.Phase != "idle" && !welcome && DateTime.UtcNow - stoppedAt < RoomSyncAnswerTimeout) return;
                _roomStopSentAt = null;
            }

            if (welcome && ResumeRoomAfterReconnect(previous, state)) return;

            _roomState = state;
            _currentMediaOwnerId = state.HostOwnerId;
            if (Diagnostics.SyncDebug.Enabled && (welcome || previous == null || previous.LoadId != state.LoadId || previous.Phase != state.Phase))
            {
                Diagnostics.SyncDebug.Log($"{(welcome ? "Welcome" : "State")}: load {state.LoadId}, phase {state.Phase}, "
                    + $"position {state.PositionMs} ms, host {(IsRoomHost ? "yes" : "no")}.");
            }

            if (_roomOwnSeekMs is { } seekMs && state.HostOwnerId == _config.OwnerId
                && Math.Abs(state.PositionMs - seekMs) <= RoomSyncJumpThresholdMs)
            {
                _roomOwnSeekMs = null; // the server has our seek
            }
            if (_roomSkipLoadId != 0 && state.LoadId != _roomSkipLoadId) _roomSkipLoadId = 0;

            if (!string.IsNullOrEmpty(state.HostOwnerId))
            {
                if (state.HostOwnerId != _config.OwnerId && _isLocalDj)
                {
                    _pluginLog.Information("[RoomSync] Someone else controls the media now. Stepping down as host.");
                    _isLocalDj = false;
                }
                else if (state.HostOwnerId == _config.OwnerId && state.LoadId > 0)
                {
                    _isLocalDj = true;
                    // Our share was accepted (same as a successful push in the original code).
                    if (IsLocalStreamFor(state)) ClearLocalPlaybackSyncProtection();
                }
            }

            if (state.LoadId != _roomMembersLoadId)
            {
                _roomMembers = new List<RoomSyncMember>();
                _roomMembersLoadId = state.LoadId;
                _roomLastMembersLog = string.Empty;
            }

            if (state.Phase == "idle" || string.IsNullOrEmpty(state.Url))
            {
                _roomPendingLoadId = 0;
                _roomSettleLoadId = 0;
                _roomStartPending = false;
                FollowRoomStop(previous);
                return;
            }

            // Not loading it here: say so again, or the room waits for us.
            if (welcome && _roomSkipLoadId == state.LoadId) ReportRoomCannotLoad(state, "it could not be loaded here");

            _lastServerMediaStateLocationKey = _roomSync.LocationKey;
            SaveRoomStateLocally(state);

            if (_mediaManager != null && _mediaManager.IsFFmpegPlaying)
            {
                if (IsRoomLink(state, _lastStreamURL))
                {
                    // Emulation: the running FFmpeg stream is the room's video. It cannot be held or moved.
                    _roomPendingLoadId = 0;
                    if (state.Phase == "waiting" && _roomReportedLoadId != state.LoadId) ReportRoomLoaded(state.LoadId);
                    return;
                }
                ReportRoomCannotLoad(state, "a local FFmpeg stream is playing"); // never interrupt it
                return;
            }
            var activeStream = _mediaManager?.ActiveStream;
            bool localIsPlaying = activeStream?.PlaybackState == NAudio.Wave.PlaybackState.Playing || _isResolvingMedia;
            if (IsLocalPlaybackSyncProtected() && localIsPlaying && !IsLocalStreamFor(state))
            {
                _pluginLog.Information("[RoomSync] Ignoring room media because local playback is sync-protected (room share failed).");
                ReportRoomCannotLoad(state, "local playback is sync-protected");
                return;
            }

            if (_roomPendingLoadId == state.LoadId) return; // no reload: it finishes in UpdateRoomPendingLoad

            if (_roomSkipLoadId == state.LoadId && _roomSkipReason == RoomSkipReason.Ended
                && ExpectedRoomPosition(state) < _roomSkipEndedAtMs - RoomSyncRewatchMs)
            {
                _roomSkipLoadId = 0; // the host went back: watch it again
            }

            // The host loaded the same link again (e.g. Loop): our old video may be ending just now, load it anew.
            // A reconnect to the same load has the same load id and does not reload.
            bool newLoadFromHost = previous != null && previous.LoadId != state.LoadId
                && state.HostOwnerId != _config.OwnerId;

            if (!IsLocalStreamFor(state) || newLoadFromHost)
            {
                if (_isResolvingMedia && IsRoomLink(state, _resolvingMediaUrl))
                {
                    // Already loading this link (e.g. the host who pasted it).
                    BeginRoomPendingLoad(state.LoadId);
                    return;
                }
                if (_roomSkipLoadId == state.LoadId) return; // it failed, ended or was replaced here
                if (!HasActiveWorldScreens())
                {
                    StopMediaIfNoPlayableTarget();
                    ReportRoomCannotLoad(state, "no TV here");
                    return;
                }
                if (_playerObject == null) return; // not set up yet: a later state loads it

                _pluginLog.Information($"[RoomSync] Loading room media {state.Url} (phase {state.Phase}).");
                _mediaQueue.Clear();
                foreach (var url in ParsePlaylist(state.PlaylistJson)) _mediaQueue.Enqueue(url);

                BeginRoomPendingLoad(state.LoadId);
                long start = ExpectedRoomPosition(state);
                PlayRouted(state.Url, CurrentAudioSource, (int)Math.Min(int.MaxValue, Math.Max(0, start)), isAutoSync: true);
                return;
            }

            // The room's media is already loaded locally.
            if (state.Phase == "waiting" && _roomReportedLoadId != state.LoadId && _roomSettleLoadId != state.LoadId)
            {
                BeginRoomPendingLoad(state.LoadId);
                return;
            }

            switch (state.Phase)
            {
                case "playing":
                    ApplyRoomPlaying(state);
                    break;
                case "paused":
                    if (IsRoomHost && _mediaManager?.ActiveStream is { } hostStream
                        && hostStream.PlaybackState != NAudio.Wave.PlaybackState.Stopped)
                    {
                        // The room's pause, not a private one: the room may start this video again.
                        _roomPausedByRoom = true;
                        _isIntentionallyPaused = false;
                    }
                    HoldForRoom(state.PositionMs);
                    break;
                case "waiting":
                    HoldForRoom(state.PositionMs);
                    break;
            }
        }

        /// <summary>
        /// The room paused only because we were gone (our connection dropped) while our video kept playing:
        /// carry on from where we are.
        /// </summary>
        private bool ResumeRoomAfterReconnect(RoomSyncMessage? previous, RoomSyncMessage state)
        {
            if (previous == null || previous.Phase != "playing" || state.Phase != "paused"
                || previous.LoadId != state.LoadId || state.HostOwnerId != _config.OwnerId) return false;

            var activeStream = _mediaManager?.ActiveStream;
            if (!IsLocalStreamFor(state) || activeStream!.PlaybackState != NAudio.Wave.PlaybackState.Playing) return false;

            _roomState = state;
            SendRoomControl("play", _lastStreamIsLive ? null : activeStream.Time);
            return true;
        }

        /// <summary>Someone stopped the room, or the host's queue ran out: stop here too.</summary>
        private void FollowRoomStop(RoomSyncMessage? previous)
        {
            if (_roomSync == null || previous == null || previous.Phase == "idle") return;
            bool loadingIt = _isResolvingMedia && IsRoomLink(previous, _resolvingMediaUrl);
            if (!loadingIt && !IsRoomLink(previous, _lastStreamURL)) return;

            _mediaQueue.Clear();
            if (_config.RoomMediaStates.Remove(_roomSync.LocationKey)) MarkConfigDirty();

            var activeStream = _mediaManager?.ActiveStream;
            long duration = GetPlaybackDurationMs();
            if (!loadingIt && activeStream != null && activeStream.PlaybackState == NAudio.Wave.PlaybackState.Playing
                && duration > 0 && duration - activeStream.Time <= RoomSyncFinishMs)
            {
                // Nearly over: let it finish. The room is idle, so its end must not load, loop or share anything.
                _roomStopFinishGeneration = Volatile.Read(ref _mediaLoadGeneration);
                EndLog("Room stopped with almost nothing left: this video finishes on its own.");
                return;
            }

            CancelPendingMediaLoad();
            ResetStreamValues();
        }

        /// <summary>
        /// A paused room sends nothing more, so if its video was skipped because the TVs had not arrived yet,
        /// ask for the state again.
        /// </summary>
        private void RequestRoomStateIfTvsArrived()
        {
            var state = _roomState;
            if (_roomSync == null || state == null || state.Phase == "idle" || state.LoadId == _roomTvRequestLoadId) return;
            if (!HasActiveWorldScreens() || IsLocalStreamFor(state) || _isResolvingMedia || _roomOwnLoad != null
                || _roomPendingLoadId == state.LoadId || _roomSkipLoadId == state.LoadId) return;

            _roomTvRequestLoadId = state.LoadId;
            RequestRoomSyncState();
        }

        /// <summary>We won't load this link: tell the server so the room does not wait for us (the host sees an X).</summary>
        private void ReportRoomCannotLoad(RoomSyncMessage state, string reason)
        {
            if (_roomSync == null || state.Phase != "waiting" || _roomReportedLoadId == state.LoadId) return;
            _roomReportedLoadId = state.LoadId;
            _roomPendingLoadId = 0;
            _roomSync.Send(new { type = "loadFailed", loadId = state.LoadId });
            Diagnostics.SyncDebug.Log($"Reported to server: loadFailed, load {state.LoadId} ({reason}).");
            _pluginLog.Information($"[RoomSync] Not loading room media (load {state.LoadId}): {reason}.");
        }

        private void BeginRoomPendingLoad(int loadId)
        {
            if (_roomPendingLoadId == loadId) return;
            _roomPendingLoadId = loadId;
            _roomPendingLoadSince = DateTime.UtcNow;
            _roomNoStreamSince = null;
            _roomSettleLoadId = 0;
        }

        private void ReportRoomLoaded(int loadId)
        {
            _roomSettleLoadId = 0;
            _roomReportedLoadId = loadId;
            _roomSync?.Send(new { type = "loaded", loadId });
            Diagnostics.SyncDebug.Log($"Reported to server: loaded, load {loadId}.");
            _pluginLog.Information($"[RoomSync] Loaded room media (load {loadId}).");
        }

        /// <summary>Playback of the room's link failed here: the room must not wait, and we don't load it again.</summary>
        private void GiveUpOnRoomLoad()
        {
            var state = _roomState;
            if (_roomSync == null || state == null || state.Phase == "idle" || !IsRoomLink(state, _lastStreamURL)) return;
            FailRoomLoad(state.LoadId, "playback failed");
        }

        private void FailRoomLoad(int loadId, string reason)
        {
            _roomPendingLoadId = 0;
            _roomSettleLoadId = 0;
            _roomReportedLoadId = loadId;
            SkipRoomLoad(loadId, RoomSkipReason.Failed);
            _roomSync?.Send(new { type = "loadFailed", loadId });
            Diagnostics.SyncDebug.Log($"Reported to server: loadFailed, load {loadId} ({reason}).");
            _pluginLog.Warning($"[RoomSync] Could not load room media (load {loadId}): {reason}.");
        }

        /// <summary>The Refresh button also tries a link that failed or ended here once more.</summary>
        private void RetryRoomLoad()
        {
            if (_roomSkipLoadId == 0) return;
            // A private video still on the screen is what Refresh reloads; with an empty screen, load the room's.
            if (_roomSkipReason == RoomSkipReason.Replaced
                && (_isResolvingMedia || _mediaManager?.ActiveStream != null || _mediaManager?.IsFFmpegPlaying == true)) return;
            _roomSkipLoadId = 0;
            RequestRoomSyncState();
        }

        private void SaveRoomStateLocally(RoomSyncMessage state)
        {
            string key = _roomSync?.LocationKey ?? string.Empty;
            if (string.IsNullOrEmpty(key)) return;
            var local = new RoomMediaState
            {
                CurrentUrl = state.Url,
                TimecodeMs = state.PositionMs,
                Playlist = ParsePlaylist(state.PlaylistJson),
            };
            if (!_config.RoomMediaStates.TryGetValue(key, out var existing) || !RoomMediaStatesEqual(existing, local))
            {
                _config.RoomMediaStates[key] = local;
                MarkConfigDirty();
            }
        }

        private static List<string> ParsePlaylist(string? json)
        {
            if (string.IsNullOrEmpty(json)) return new List<string>();
            try
            {
                return new List<string>(System.Text.Json.JsonSerializer.Deserialize<string[]>(json) ?? Array.Empty<string>());
            }
            catch
            {
                return new List<string>();
            }
        }

        /// <summary>Where the host's video is now: positionMs + (shared now − atServerMs) while playing.</summary>
        private long ExpectedRoomPosition(RoomSyncMessage state)
        {
            if (state.Phase != "playing" || _roomSync == null) return state.PositionMs;
            long elapsed = Math.Max(0, _roomSync.SharedNowMs - state.AtServerMs);
            long expected = state.PositionMs + elapsed;
            // A link shared at paste time has no duration on the server: use ours, if our video is that link.
            double? duration = state.DurationMs ?? (IsRoomLink(state, _lastStreamURL) ? _currentMediaDurationMs : null);
            if (duration.HasValue && duration.Value > 0 && expected >= duration.Value)
            {
                // Let VLC reach the end by itself instead of seeking past it.
                expected = Math.Max(0, (long)duration.Value - 500);
            }
            return expected;
        }

        /// <summary>Where a freshly loaded video should start: where the room is, if the room has this link.</summary>
        private int LoadStartTimeMs(string url, int startTimeMs, bool isAutoSync, DateTime resolutionStartTime)
        {
            var state = _roomState;
            bool hasRoom = _roomSync != null && state != null && state.Phase != "idle";
            if (hasRoom && _roomOwnLoad == null && IsRoomLink(state!, url))
            {
                return (int)Math.Clamp(ExpectedRoomPosition(state!), 0, int.MaxValue);
            }
            // Without a room, an automatic load starts late by the time it took to resolve.
            if (isAutoSync && !hasRoom)
            {
                return startTimeMs + (int)(DateTime.UtcNow - resolutionStartTime).TotalMilliseconds;
            }
            return startTimeMs;
        }

        private bool CanTimecodeSync()
        {
            var activeStream = _mediaManager?.ActiveStream;
            return activeStream != null && !_lastStreamIsLive && activeStream.IsTimecodeSeekable;
        }

        /// <summary>Pause (because of the room) and stand at positionMs.</summary>
        private void HoldForRoom(long positionMs)
        {
            var activeStream = _mediaManager?.ActiveStream;
            if (activeStream == null) return;
            _roomHoldLastAttempt = DateTime.UtcNow; // the first repeat comes 0.5 s later
            bool canPause = activeStream.CanPause;
            bool isPlaying = activeStream.PlaybackState == NAudio.Wave.PlaybackState.Playing;
            if (Diagnostics.SyncDebug.Enabled)
            {
                bool busy = activeStream.IsVlcBusy;
                string pause = !canPause ? "not sent (cannot pause)" : !isPlaying ? "not needed (not playing)" : busy ? "sent, but VLC is busy (skipped)" : "sent";
                Diagnostics.SyncDebug.Log($"Hold: VLC {activeStream.VlcState}, position {activeStream.Time} ms, room {positionMs} ms, "
                    + $"CanPause {canPause}, busy {busy}, pause {pause}.");
            }
            // VLC 3.0 stops an input that cannot pause when asked to pause it (some live streams): leave those.
            if (!canPause) return;
            if (isPlaying)
            {
                activeStream.Pause();
                _roomPausedByRoom = true;
            }
            if (CanTimecodeSync() && Math.Abs(activeStream.Time - positionMs) > RoomSyncJumpThresholdMs)
            {
                SeekToMs(positionMs, "hold for the room", syncToServer: false, userInitiated: false);
            }
            RefreshRoomHold();
        }

        /// <summary>
        /// The first pause (HoldForRoom) is lost when VLC is busy or still opening. While the room holds playback,
        /// ask again every 0.5 s if VLC still plays, and seek once if it stands paused at the wrong place.
        /// </summary>
        private void UpdateRoomRepeatedHold()
        {
            var state = _roomState;
            if (_roomSync == null || state == null) return;
            if (!_roomSync.IsConnected)
            {
                _roomHoldSeekKey = null; // allow a seek again after a disconnect
                return;
            }

            RefreshRoomHold();
            // 1. The room holds playback; with phase playing only before the start time (a small clock
            //    correction must not pause a video that has just started).
            if (!_roomHoldsPlayback) return;
            if (state.Phase == "playing" && !_roomStartPending) return;
            // 2. Connected (checked above): while disconnected Play works only on this screen and must not be undone.
            // 3. Not starting up: no resolve, no pending load, a picture or a clock, and no start seek still to come.
            var activeStream = _mediaManager?.ActiveStream;
            if (activeStream == null || _isResolvingMedia || _roomPendingLoadId != 0 || !HasLoaded(activeStream)) return;
            // 4. VLC 3.0 stops a source that cannot pause.
            if (!activeStream.CanPause) return;
            // 5. At least 0.5 s since the last attempt.
            if (DateTime.UtcNow - _roomHoldLastAttempt < RoomSyncHoldRepeat) return;

            var vlcState = activeStream.VlcState;
            if (vlcState == LibVLCSharp.Shared.VLCState.Playing)
            {
                // Only Pause(): every seek makes VLC buffer again.
                _roomHoldLastAttempt = DateTime.UtcNow;
                bool busy = activeStream.IsVlcBusy;
                activeStream.Pause();
                _roomPausedByRoom = true; // without it ApplyRoomPlaying would not start the video itself
                Diagnostics.SyncDebug.Log($"Hold again: VLC {vlcState}, position {activeStream.Time} ms, room {state.PositionMs} ms, "
                    + $"CanPause True, busy {busy}, pause {(busy ? "sent, but VLC is busy (skipped)" : "sent")}.");
                return;
            }

            if (vlcState != LibVLCSharp.Shared.VLCState.Paused) return;
            if (!CanTimecodeSync() || Math.Abs(activeStream.Time - state.PositionMs) <= RoomSyncJumpThresholdMs) return;
            // Our own seek waits for the server's answer: do not pull the bar back to the old place.
            if (_roomOwnSeekMs != null && DateTime.UtcNow - _roomOwnSeekAt < RoomSyncAnswerTimeout) return;
            // One seek per load, phase and room position.
            var key = (state.LoadId, state.Phase, state.PositionMs);
            if (_roomHoldSeekKey == key) return;
            _roomHoldSeekKey = key;
            _roomHoldLastAttempt = DateTime.UtcNow;
            Diagnostics.SyncDebug.Log($"Hold again: VLC {vlcState}, position {activeStream.Time} ms, room {state.PositionMs} ms, "
                + $"CanPause True, busy {activeStream.IsVlcBusy}, seek once to the room's position.");
            SeekToMs(state.PositionMs, "hold again", syncToServer: false, userInitiated: false);
        }

        /// <param name="justLoaded">Our video just finished loading: align it, also when we are the host.</param>
        private void ApplyRoomPlaying(RoomSyncMessage state, bool justLoaded = false)
        {
            var activeStream = _mediaManager?.ActiveStream;
            if (activeStream == null || _roomSync == null) return;

            // Start in the future: wait paused at positionMs, then everyone starts together.
            if (_roomSync.SharedNowMs < state.AtServerMs)
            {
                CancelRoomJumpWait();
                CancelRoomJumpLanding();
                if (activeStream.PlaybackState == NAudio.Wave.PlaybackState.Playing || _roomPausedByRoom)
                {
                    HoldForRoom(state.PositionMs);
                    _roomPausedByRoom = true;
                }
                _roomStartPending = true;
                return;
            }
            bool startWasPending = _roomStartPending;
            _roomStartPending = false;
            // Before the resume: a newer host update must not end a jump's wait early (UpdateRoomJumpWait does).
            if (_roomJumpTargetMs != null || _roomJumpLandingSince != null) return;

            bool resumed = false;
            if (activeStream.PlaybackState != NAudio.Wave.PlaybackState.Playing)
            {
                // Only start again what the room paused; a friend's own pause stays until they press Play.
                if (!_roomPausedByRoom || _isIntentionallyPaused) return;
                activeStream.Resume();
                _roomPausedByRoom = false;
                resumed = true;
                Diagnostics.SyncDebug.Log($"Start: resumed, VLC {activeStream.VlcState}, position {activeStream.Time} ms, room {state.PositionMs} ms.");
            }

            if (IsRoomHost && (resumed || startWasPending)) BeginRoomStartLog(activeStream, state.LoadId);
            if (IsRoomHost && !justLoaded) return; // the host is the reference

            if (_roomOwnSeekMs != null)
            {
                if (DateTime.UtcNow - _roomOwnSeekAt < RoomSyncAnswerTimeout) return;
                _roomOwnSeekMs = null;
            }
            if (!CanTimecodeSync()) return;
            long expected = ExpectedRoomPosition(state);
            long local = activeStream.Time;

            ResetRoomJumpCountForNewLoad(state.LoadId);
            long timeline = state.PositionMs - state.AtServerMs;
            bool hostSkipped = _roomLastTimelineMs is { } last && Math.Abs(timeline - last) > RoomSyncSeekDetectMs;
            // A host video that stands still also looks like a skip: the timeline only falls, the position does not go back.
            bool followSkip = hostSkipped && (timeline > _roomLastTimelineMs || state.PositionMs < _roomLastPositionMs);
            // The host's own position went back (a host video that only buffers does not go back).
            bool hostWentBack = hostSkipped && state.PositionMs < _roomLastPositionMs - RoomSyncSeekDetectMs;
            _roomLastTimelineMs = timeline;
            _roomLastPositionMs = state.PositionMs;
            bool atOnce = justLoaded || hostSkipped;
            if (atOnce)
            {
                _roomJumpMisses = 0;
                _roomJumpUnjudged = false;
            }

            // Right after a jump VLC's clock is not to be trusted: neither judge it nor jump again.
            if (!atOnce && DateTime.UtcNow - _roomLastJumpAt < RoomSyncJumpPause) return;
            if (Math.Abs(local - expected) <= RoomSyncJumpThresholdMs)
            {
                _roomJumpMisses = 0;
                _roomJumpUnjudged = false;
                return;
            }
            if (_roomJumpUnjudged)
            {
                _roomJumpUnjudged = false;
                _roomJumpMisses++;
                if (_roomJumpMisses == RoomSyncJumpMaxMisses)
                {
                    Diagnostics.SyncDebug.Log($"[RoomSync] {_roomJumpMisses} jumps in a row did not land: playing on, one try every {RoomSyncJumpBackOff.TotalSeconds:0} s.");
                }
            }
            if (_roomJumpMisses >= RoomSyncJumpMaxMisses && DateTime.UtcNow - _roomLastJumpAt < RoomSyncJumpBackOff) return;

            if (IsRoomHost) // our video just loaded: align it, no waiting
            {
                JumpDirectly(activeStream, local, expected);
                return;
            }
            StartRoomJump(state, activeStream, local, expected, followSkip, hostWentBack);
        }

        // ---------- one jump: ahead of the room, buffer paused, start when the room gets there ----------

        private void JumpDirectly(MediaPlayerCore.MediaObject stream, long local, long expected)
        {
            _roomLastJumpAt = DateTime.UtcNow;
            _roomJumpUnjudged = true;
            Diagnostics.SyncDebug.Log($"[RoomSync] Jump: local {local} ms → host {expected} ms (off by {local - expected} ms, direct, clock rtt {_roomSync?.LastRoundTripMs} ms).");
            SeekToMs(expected, "room jump direct", syncToServer: false, userInitiated: false);
        }

        /// <summary>Starts the wait (_roomJumpTargetMs set), jumps directly, or does nothing (near the end, VLC busy).</summary>
        /// <param name="followSkip">The host skipped: follow it also into the last seconds.</param>
        /// <param name="hostWentBack">The host skipped back: a friend only pauses when less than 3 s ahead, otherwise jumps back too.</param>
        private void StartRoomJump(RoomSyncMessage state, MediaPlayerCore.MediaObject stream, long local, long expected, bool followSkip, bool hostWentBack)
        {
            // VLC 3.0 stops a source that cannot pause.
            if (!stream.CanPause)
            {
                JumpDirectly(stream, local, expected);
                return;
            }

            long buffering = stream.LastBufferingMs;
            long lead = buffering > 0 ? Math.Clamp(buffering + 500, 2000, 8000) : 3000;
            bool waitOnly = local > expected && local - expected <= (hostWentBack ? RoomSyncSkipBackWaitOnlyMs : RoomSyncWaitOnlyMs);
            long target = waitOnly ? local : ClampSeekTimeMs(expected + lead + _roomJumpShortfallMs);

            double duration = state.DurationMs ?? _currentMediaDurationMs ?? stream.Length;
            if (duration > 0 && target > duration - RoomSyncNoJumpBeforeEndMs)
            {
                if (!followSkip) return; // play to the end
                if (!waitOnly)
                {
                    JumpDirectly(stream, local, expected); // no time left to buffer ahead
                    return;
                }
            }
            if (stream.IsVlcBusy) return; // the pause would be lost: at the next check

            if (!waitOnly)
            {
                // Jump while playing and read where VLC really landed (UpdateRoomJumpLanding): no pause here.
                _roomJumpLandingSince = DateTime.UtcNow;
                _roomJumpLandingStream = stream;
                _roomJumpLandingLoadId = state.LoadId;
                _roomJumpLandingHostId = state.HostOwnerId;
                _roomJumpLandingTimelineMs = state.PositionMs - state.AtServerMs;
                _roomJumpLandingTargetMs = target;
                Diagnostics.SyncDebug.Log($"[RoomSync] Jump: local {local} ms, host {expected} ms (off by {local - expected} ms), "
                    + $"to {target} ms, lead {lead} ms, shortfall {_roomJumpShortfallMs} ms, last buffering {buffering} ms, "
                    + $"clock rtt {_roomSync?.LastRoundTripMs} ms{(hostWentBack ? ", the host skipped back" : "")}.");
                SeekToMs(target, "room jump ahead", syncToServer: false, userInitiated: false);
                return;
            }

            _roomJumpTargetMs = target;
            _roomJumpStream = stream;
            _roomJumpLoadId = state.LoadId;
            _roomJumpHostId = state.HostOwnerId;
            _roomJumpTimelineMs = state.PositionMs - state.AtServerMs;
            _roomJumpSince = DateTime.UtcNow;
            _roomPausedByRoom = true;
            RefreshRoomHold(); // from here nothing else starts the video

            Diagnostics.SyncDebug.Log($"[RoomSync] Jump: local {local} ms, host {expected} ms (off by {local - expected} ms), "
                + "waiting for the room"
                + $", last buffering {buffering} ms, clock rtt {_roomSync?.LastRoundTripMs} ms{(hostWentBack ? ", the host skipped back" : "")}.");
            stream.Pause();
        }

        /// <summary>
        /// After a jump that plays on: once VLC's real time is known, wait for the room (ahead), or finish (in sync or
        /// behind; behind makes the next jump go further). Misses are counted only by the judge in ApplyRoomPlaying.
        /// </summary>
        private void UpdateRoomJumpLanding()
        {
            if (_roomJumpLandingSince is not { } since) return;
            var state = _roomState;
            var stream = _mediaManager?.ActiveStream;
            if (_roomSync == null || state == null || stream == null || stream != _roomJumpLandingStream || _isResolvingMedia
                || state.LoadId != _roomJumpLandingLoadId
                || (stream.PlaybackState != NAudio.Wave.PlaybackState.Playing
                    && (_isIntentionallyPaused || (DateTime.UtcNow - since).TotalMilliseconds >= RoomSyncLandingStartGraceMs)))
            {
                CancelRoomJumpLanding();
                return;
            }
            if (!_roomSync.IsConnected || state.Phase != "playing")
            {
                CancelRoomJumpLanding(); // the video plays on, or the room holds it
                return;
            }
            if (state.HostOwnerId != _roomJumpLandingHostId
                || Math.Abs(state.PositionMs - state.AtServerMs - _roomJumpLandingTimelineMs) > RoomSyncSeekDetectMs)
            {
                CancelRoomJumpLanding();
                ApplyRoomPlaying(state); // another host, or the host skipped: start again
                return;
            }

            if (!stream.TryGetLandedTime(out long landed))
            {
                if (DateTime.UtcNow - since >= RoomSyncJumpWaitLimit)
                {
                    Diagnostics.SyncDebug.Log("[RoomSync] Jump landing not read in time: the video plays on.");
                    EndRoomJumpLanding();
                }
                return;
            }

            long expected = ExpectedRoomPosition(state);
            long diff = landed - expected;
            long target = _roomJumpLandingTargetMs;
            if (diff > RoomSyncJumpThresholdMs)
            {
                if (stream.IsVlcBusy) return; // the pause would be lost: next update
                stream.Pause();
                _roomJumpTargetMs = landed;
                _roomJumpStream = stream;
                _roomJumpLoadId = state.LoadId;
                _roomJumpHostId = state.HostOwnerId;
                _roomJumpTimelineMs = state.PositionMs - state.AtServerMs;
                _roomJumpSince = DateTime.UtcNow;
                _roomPausedByRoom = true;
                _roomJumpLandingSince = null;
                _roomJumpLandingStream = null;
                RefreshRoomHold(); // from here nothing else starts the video
                Diagnostics.SyncDebug.Log($"[RoomSync] Jump landed: target {target} ms, landed {landed} ms, room {expected} ms → waiting.");
                return;
            }

            if (diff < -RoomSyncJumpThresholdMs)
            {
                _roomJumpShortfallMs = Math.Min(15000, Math.Max(_roomJumpShortfallMs, target - landed + 500));
                Diagnostics.SyncDebug.Log($"[RoomSync] Jump landed: target {target} ms, landed {landed} ms, room {expected} ms → behind (shortfall {_roomJumpShortfallMs} ms).");
            }
            else
            {
                Diagnostics.SyncDebug.Log($"[RoomSync] Jump landed: target {target} ms, landed {landed} ms, room {expected} ms → in sync.");
            }
            EndRoomJumpLanding();
        }

        /// <summary>The landing is over and the video plays on: the next check judges the jump.</summary>
        private void EndRoomJumpLanding()
        {
            _roomJumpLandingSince = null;
            _roomJumpLandingStream = null;
            _roomLastJumpAt = DateTime.UtcNow; // the gap counts from here
            _roomJumpUnjudged = true;
        }

        /// <summary>Forget the landing without judging it: whoever ends it decides what happens next.</summary>
        private void CancelRoomJumpLanding()
        {
            if (_roomJumpLandingSince == null) return;
            _roomJumpLandingSince = null;
            _roomJumpLandingStream = null;
            _roomJumpUnjudged = false;
        }

        private void UpdateRoomJumpWait()
        {
            if (_roomJumpTargetMs is not { } target) return;
            var state = _roomState;
            var stream = _mediaManager?.ActiveStream;
            if (_roomSync == null || state == null || stream == null || stream != _roomJumpStream || _isResolvingMedia
                || state.LoadId != _roomJumpLoadId || stream.PlaybackState == NAudio.Wave.PlaybackState.Stopped)
            {
                CancelRoomJumpWait();
                return;
            }
            if (!_roomSync.IsConnected)
            {
                PlayAfterRoomJump(stream, "connection lost");
                _roomJumpUnjudged = false;
                return;
            }
            if (state.Phase != "playing")
            {
                CancelRoomJumpWait(); // the room holds it now (HoldForRoom)
                return;
            }
            if (state.HostOwnerId != _roomJumpHostId)
            {
                CancelRoomJumpWait();
                ApplyRoomPlaying(state);
                return;
            }

            long timeline = state.PositionMs - state.AtServerMs;
            long expected = ExpectedRoomPosition(state);
            if (Math.Abs(timeline - _roomJumpTimelineMs) > RoomSyncSeekDetectMs)
            {
                // The host skipped: start again with the new time. Our video stands at the old target.
                _roomJumpTargetMs = null;
                _roomJumpMisses = 0;
                _roomJumpUnjudged = false;
                bool hostWentBack = state.PositionMs < _roomLastPositionMs - RoomSyncSeekDetectMs; // before it is overwritten
                _roomLastTimelineMs = timeline;
                _roomLastPositionMs = state.PositionMs;
                // true also when the host's video only buffers after its skip: ending the wait would play on ahead.
                if (Math.Abs(target - expected) > RoomSyncJumpThresholdMs) StartRoomJump(state, stream, target, expected, followSkip: true, hostWentBack: hostWentBack);
                // A new jump that plays on (landing) needs the video playing too: start it after the seek.
                if (_roomJumpTargetMs == null) PlayAfterRoomJump(stream, _roomJumpLandingSince != null ? "new jump, landing" : "no new jump needed or possible");
                return;
            }

            _roomLastPositionMs = state.PositionMs; // else it is too old to tell a later skip back
            bool ready = !stream.IsBuffering && expected >= target;
            if (!ready && DateTime.UtcNow - _roomJumpSince < RoomSyncJumpWaitLimit) return;
            PlayAfterRoomJump(stream, ready ? "ready" : "waited long enough");
        }

        private void PlayAfterRoomJump(MediaPlayerCore.MediaObject stream, string reason)
        {
            Diagnostics.SyncDebug.Log($"[RoomSync] Jump wait ended ({reason}) after {(DateTime.UtcNow - _roomJumpSince).TotalMilliseconds:0} ms, "
                + $"buffering took {stream.LastBufferingMs} ms{(stream.IsBuffering ? " and is still running" : "")}.");
            _roomJumpTargetMs = null;
            _roomJumpStream = null;
            _roomLastJumpAt = DateTime.UtcNow; // the gap counts from here
            _roomJumpUnjudged = true;
            RefreshRoomHold();
            if (_isIntentionallyPaused) return;
            stream.Resume();
            // VLC busy: the resume was skipped, ApplyRoomPlaying starts it at the next update.
            if (!stream.IsVlcBusy) _roomPausedByRoom = false;
        }

        /// <summary>Forget the wait without starting the video: whoever ends it decides that.</summary>
        private void CancelRoomJumpWait()
        {
            if (_roomJumpTargetMs == null) return;
            _roomJumpTargetMs = null;
            _roomJumpStream = null;
            _roomJumpUnjudged = false;
            RefreshRoomHold();
        }

        private void ResetRoomJumpCountForNewLoad(int loadId)
        {
            if (_roomJumpCountLoadId == loadId) return;
            _roomJumpCountLoadId = loadId;
            _roomJumpMisses = 0;
            _roomJumpUnjudged = false;
            _roomJumpShortfallMs = 0;
            _roomLastTimelineMs = null;
            _roomLastPositionMs = null;
            _roomLastJumpAt = DateTime.MinValue;
        }

        /// <summary>Sync log only: a friend's difference to the room 3 s after the start, then every 10 s.</summary>
        private void UpdateRoomDiffLog()
        {
            var state = _roomState;
            var stream = _mediaManager?.ActiveStream;
            if (!Diagnostics.SyncDebug.Enabled || _roomSync == null || !_roomSync.IsConnected || state == null || IsRoomHost
                || state.Phase != "playing" || _roomSync.SharedNowMs < state.AtServerMs || _roomJumpTargetMs != null
                || stream == null || stream.PlaybackState != NAudio.Wave.PlaybackState.Playing || _lastStreamIsLive
                || !IsLocalStreamFor(state))
            {
                _roomDiffLogAt = null;
                return;
            }
            if (_roomDiffLogAt == null || _roomDiffLogLoadId != state.LoadId)
            {
                _roomDiffLogLoadId = state.LoadId;
                _roomDiffLogAt = DateTime.UtcNow.AddSeconds(3);
                return;
            }
            if (DateTime.UtcNow < _roomDiffLogAt) return;
            _roomDiffLogAt = DateTime.UtcNow.AddSeconds(10);
            long local = stream.Time;
            long expected = ExpectedRoomPosition(state);
            Diagnostics.SyncDebug.Log($"Difference to the room: {local - expected} ms (local {local} ms, room {expected} ms).");
        }

        // ---------- per frame ----------

/// <summary>When our load of the room's link finishes: hold or start as the room says, and report it.</summary>
        private void UpdateRoomPendingLoad()
        {
            if (_roomPendingLoadId == 0 || _roomOwnLoad != null) return;
            var state = _roomState;
            if (_roomSync == null || state == null || state.LoadId != _roomPendingLoadId || state.Phase == "idle")
            {
                _roomPendingLoadId = 0;
                return;
            }

            int loadId = _roomPendingLoadId;
            if (IsRoomFFmpegStream(state))
            {
                _roomPendingLoadId = 0;
                ReportRoomLoaded(loadId);
                return;
            }

            var activeStream = _mediaManager?.ActiveStream;
            if (!_isResolvingMedia && IsLocalStreamFor(state) && HasLoaded(activeStream!))
            {
                _roomPendingLoadId = 0;
                if (state.Phase == "playing")
                {
                    _roomPausedByRoom = true; // allow ApplyRoomPlaying to start it
                    ApplyRoomPlaying(state, justLoaded: true);
                    ReportRoomLoaded(loadId);
                    return;
                }
                HoldForRoom(state.PositionMs);
                if (activeStream!.CanPause)
                {
                    _roomSettleLoadId = loadId;
                    _roomSettleSince = DateTime.UtcNow;
                }
                else
                {
                    ReportRoomLoaded(loadId);
                }
                return;
            }

            bool noStream = !_isResolvingMedia
                && (!IsLocalStreamFor(state) || activeStream!.VlcState == LibVLCSharp.Shared.VLCState.Error);
            if (noStream) _roomNoStreamSince ??= DateTime.UtcNow;
            else _roomNoStreamSince = null;

            if (_roomNoStreamSince is { } since && DateTime.UtcNow - since > RoomSyncNoStreamTimeout)
            {
                FailRoomLoad(loadId, "no video to play");
            }
            else if (DateTime.UtcNow - _roomPendingLoadSince > RoomSyncLoadTimeout)
            {
                FailRoomLoad(loadId, $"not loaded within {RoomSyncLoadTimeout.TotalSeconds:0} s");
            }
        }

        private bool IsRoomFFmpegStream(RoomSyncMessage state)
        {
            return _mediaManager?.IsFFmpegPlaying == true && IsRoomLink(state, _lastStreamURL);
        }

        /// <summary>A picture or a running clock, and no seek of VLC's own still to come.</summary>
        private bool HasLoaded(MediaPlayerCore.MediaObject stream)
        {
            var vlcState = stream.VlcState;
            if (vlcState != LibVLCSharp.Shared.VLCState.Playing && vlcState != LibVLCSharp.Shared.VLCState.Paused) return false;
            // VLC seeks to the start position 2 s after it starts; a hold before that would be undone.
            if (stream.IsPendingResumeSeek || stream.IsStartSeekPending) return false;
            if (stream.Time > 0) return true;
            lock (_mediaManager!.FrameLock)
            {
                return _mediaManager.LastFrameWidth > 0 && _mediaManager.LastFrame is { Length: > 0 };
            }
        }

        /// <summary>Report "loaded" once the held video stands at the room's position.</summary>
        private void UpdateRoomSettle()
        {
            if (_roomSettleLoadId == 0) return;
            var state = _roomState;
            if (_roomSync == null || state == null || state.LoadId != _roomSettleLoadId || state.Phase == "idle" || _roomOwnLoad != null)
            {
                _roomSettleLoadId = 0;
                return;
            }

            var activeStream = _mediaManager?.ActiveStream;
            bool standing = activeStream != null && activeStream.VlcState == LibVLCSharp.Shared.VLCState.Paused
                && (!CanTimecodeSync() || Math.Abs(activeStream.Time - state.PositionMs) <= RoomSyncJumpThresholdMs);
            if (state.Phase == "playing" || standing || DateTime.UtcNow - _roomSettleSince > RoomSyncSettleTimeout)
            {
                ReportRoomLoaded(_roomSettleLoadId);
            }
        }

                private void UpdateRoomScheduledStart()
        {
            var state = _roomState;
            if (!_roomStartPending || _roomSync == null || state == null || _roomOwnLoad != null) return;
            if (state.Phase != "playing")
            {
                _roomStartPending = false;
                return;
            }
            if (_roomSync.SharedNowMs >= state.AtServerMs)
            {
                ApplyRoomPlaying(state);
            }
        }

        /// <summary>The host sends its position every 2 s while playing.</summary>
        private void UpdateRoomHostTick()
        {
            var state = _roomState;
            if (_roomSync == null || state == null || !_isLocalDj || !IsRoomHost || state.Phase != "playing") return;
            if (_roomStartPending || _lastStreamIsLive || _roomOwnLoad != null || _roomPendingLoadId == state.LoadId) return;
            if (DateTime.UtcNow - _roomLastTick < RoomSyncTickInterval) return;

            var activeStream = _mediaManager?.ActiveStream;
            if (activeStream == null || activeStream.PlaybackState != NAudio.Wave.PlaybackState.Playing) return;
            if (!IsLocalStreamFor(state)) return;

            _roomLastTick = DateTime.UtcNow;
            _roomSync.Send(new
            {
                type = "tick",
                loadId = state.LoadId,
                positionMs = Math.Max(0, activeStream.Time),
                sharedTimeMs = _roomSync.SharedNowMs,
            });
        }

        // ---------- plugin → server (only for something the user did) ----------

        /// <summary>A link the user chose: everyone in the area gets it now, at paste time.</summary>
        private void ShareRoomLoad(string url, long startMs)
        {
            string? key = CurrentTvPlacement?.LocationKey ?? _lastLocationKey;
            if (string.IsNullOrEmpty(key) || !IsMediaSyncLocation(key)) return;

            url = CleanUrl(url ?? string.Empty);
            // Never share local files or local StreamProxy URLs.
            bool shareable = !string.IsNullOrEmpty(url)
                && (url.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("rtmp", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("rtsp", StringComparison.OrdinalIgnoreCase))
                && !url.Contains("127.0.0.1");
            if (!shareable)
            {
                KeepLocalPlaybackFromRoom();
                return;
            }

            _isLocalDj = true;
            _currentMediaOwnerId = _config.OwnerId;
            _roomPendingLoadId = 0;
            _roomSettleLoadId = 0;
            _roomStartPending = false;
            _roomPausedByRoom = false;
            _roomOwnSeekMs = null;
            _roomStopSentAt = null;
            _roomOwnLoad = new RoomOwnLoad
            {
                Key = key,
                Url = url,
                PlaylistJson = System.Text.Json.JsonSerializer.Serialize(_mediaQueue.ToArray()),
                PositionMs = Math.Max(0, startMs),
                BypassLock = IsHousingMenuOpen || key.StartsWith("zone_"),
                PastedAt = DateTime.UtcNow,
            };

            if (_roomSync != null && _roomSync.LocationKey == key && _roomSync.IsConnected && _roomState != null)
            {
                SendRoomOwnLoad(_roomOwnLoad);
            }
            else
            {
                PrintChat("[Media Player] Not connected to the sync server yet. The link is shared once connected.");
            }
        }

        private void SendRoomOwnLoad(RoomOwnLoad own)
        {
            if (_roomSync == null) return;
            own.AfterLoadId = _roomState?.LoadId ?? 0;
            own.SentAt = DateTime.UtcNow;
            _roomSync.Send(new
            {
                type = "load",
                url = own.Url,
                playlistJson = own.PlaylistJson,
                positionMs = own.PositionMs,
                bypassLock = own.BypassLock,
            });
        }

        /// <summary>Something only this player sees (a local file): the room must not load its link over it.</summary>
        private void KeepLocalPlaybackFromRoom()
        {
            _roomOwnLoad = null;
            _roomPendingLoadId = 0;
            _roomSettleLoadId = 0;
            _roomStartPending = false;
            var state = _roomState;
            if (_roomSync == null || state == null || state.Phase == "idle") return;
            ReportRoomCannotLoad(state, "playing something only this player sees");
            SkipRoomLoad(state.LoadId, RoomSkipReason.Replaced);
        }

        /// <summary>"play", "pause", "seek" or "stop".</summary>
        private void SendRoomControl(string type, long? positionMs = null)
        {
            if (_roomSync == null) return;
            bool bypassLock = IsHousingMenuOpen || _roomSync.LocationKey.StartsWith("zone_");
            long? position = positionMs.HasValue ? Math.Max(0, positionMs.Value) : null;
            _roomSync.Send(new { type, positionMs = position, bypassLock });
            Diagnostics.SyncDebug.Log($"Reported to server: {type}, position {(position.HasValue ? position.Value + " ms" : "none")}.");
        }

        /// <summary>
        /// The user pressed Stop: it stops for everyone, unless the video on this screen is a private one.
        /// Call it before anything is cleared, so we still know what was on the screen.
        /// </summary>
        private void StopRoom()
        {
            var own = _roomOwnLoad;
            _roomOwnLoad = null;
            _roomPendingLoadId = 0;
            _roomSettleLoadId = 0;
            _roomStartPending = false;

            // Read after clearing our own load: with it set, nothing controls the room.
            var room = RoomControllingMyVideo();
            string? local = _isResolvingMedia ? _resolvingMediaUrl : _lastStreamURL;
            bool replaced = room != null && _roomSkipLoadId == room.LoadId && _roomSkipReason == RoomSkipReason.Replaced
                && !IsRoomLink(room, local);
            if (own?.SentAt != null || (room != null && !replaced))
            {
                SendRoomControl("stop");
                _roomStopSentAt = DateTime.UtcNow;
            }
            else
            {
                NoteOnlyOwnVideoStopped(local);
            }
        }

        /// <summary>A private video was stopped or ran out while the room keeps playing: say how to get back.</summary>
        private void NoteOnlyOwnVideoStopped(string? url)
        {
            var state = _roomState;
            if (state == null || state.Phase == "idle" || string.IsNullOrEmpty(url) || IsRoomLink(state, url)) return;
            PrintChat("[Media Player] Only your own video stopped. Press Refresh to watch the room's video.");
        }

        /// <summary>Our video was loaded again (refresh, retry, restart): hold or align it as the room says.</summary>
        private void AlignReloadWithRoom(string url)
        {
            var state = _roomState;
            if (_roomSync == null || state == null || state.Phase == "idle" || _roomOwnLoad != null || !IsRoomLink(state, url)) return;
            if (_roomPendingLoadId == state.LoadId)
            {
                _roomNoStreamSince = null; // a retry keeps the 60 s the load already has
                return;
            }
            BeginRoomPendingLoad(state.LoadId);
        }

        private static void EndLog(string text) => Diagnostics.SyncDebug.Log("[End] " + text);

        /// <summary>The video that was left to finish when the room stopped (-1 = none).</summary>
        private int _roomStopFinishGeneration = -1;

        /// <summary>A video reached its end. The host moves on; a friend's early end changes nothing for others.</summary>
        private void HandleVideoEnded(string source, int generation, int roomLoadId)
        {
            var state = _roomState;
            // A newer video has started or is loading since the event fired: this end belongs to the old one.
            if (generation != Volatile.Read(ref _mediaLoadGeneration) || roomLoadId != (state?.LoadId ?? 0) || _isResolvingMedia)
            {
                EndLog($"Ignored: the end belongs to an older video (source {source}, loading {_isResolvingMedia}).");
                if (roomLoadId != 0) SkipRoomLoad(roomLoadId, RoomSkipReason.Replaced);
                return;
            }

            if (generation == _roomStopFinishGeneration)
            {
                _roomStopFinishGeneration = -1;
                EndLog("Followed by: nothing, the room had stopped. The video is closed.");
                ResetStreamValues();
                return;
            }

            if (TryContinueAfterEarlyEnd(source))
            {
                EndLog("Followed by: continued after an early end.");
                return;
            }

            bool connected = _roomSync != null && _roomSync.IsConnected && state != null && state.Phase != "idle";
            bool roomVideo = connected && IsRoomLink(state!, _lastStreamURL);

            if (!string.IsNullOrEmpty(_lastStreamURL))
            {
                _config.WatchHistory.Remove(_lastStreamURL);
                _config.Save();
            }
            bool queueEmpty = _mediaQueue.Count == 0 || source == "Emulation";
            // In a running room (also while we are disconnected) only the host's room video moves it on:
            // someone else's room, or a private video, goes on without sharing.
            bool share = state == null || state.Phase == "idle"
                || (IsRoomHost && IsRoomLink(state, _lastStreamURL));

            if (roomVideo)
            {
                SkipRoomLoad(state!.LoadId, RoomSkipReason.Ended, ExpectedRoomPosition(state));
                if (!IsRoomHost)
                {
                    EndLog("Followed by: friend waits for the host.");
                    ResetStreamValues(); // only here: the host decides what the room plays next
                    return;
                }
            }

            // Loop: the same link again from 0:00. Not after a video that kept ending early: a broken
            // connection would restart the room again and again.
            if (_config.LoopEnabled && !_lastStreamIsLive && source != "Emulation" && !_earlyEndGaveUp
                && !string.IsNullOrEmpty(_lastStreamURL))
            {
                if (!share && connected) SkipRoomLoad(state!.LoadId, RoomSkipReason.Replaced);
                EndLog($"Followed by: Loop, the same video again (shared {share}).");
                PlayRouted(_lastStreamURL, CurrentAudioSource, shareToRoom: share, fromStart: true);
                return;
            }

            if (!queueEmpty)
            {
                // Connected, the next one is our own video and the room must not load over it.
                if (!share && connected) SkipRoomLoad(state!.LoadId, RoomSkipReason.Replaced);
                EndLog($"Followed by: the next video in the queue (shared {share}).");
                PlayNext(share);
                return;
            }

            EndLog(roomVideo ? "Followed by: the room stops." : "Followed by: the video is closed (nothing else queued).");
            if (roomVideo) SendRoomControl("stop");
            else NoteOnlyOwnVideoStopped(_lastStreamURL);
            ResetStreamValues();
            SaveMediaStateForCurrentLocation(logSave: false);
        }

        // ---------- safety net: a finished video that VLC never reports ----------

        private const long EndWatchStillLogMs = 2000;
        private const long EndWatchLogWindowMs = 30000;
        private const long EndWatchSteadyExtraMs = 3000;
        private const long EndWatchSilentMs = 30000;
        private const long EndWatchMaxGapMs = 2000;
        private MediaPlayerCore.MediaObject? _endWatchStream;
        /// <summary>When the conditions began to hold without a break (TickCount64, 0 = they do not hold).</summary>
        private long _endWatchSinceTick;
        private long _endWatchLastCheckTick;
        private bool _endWatchStillLogged;

        /// <summary>
        /// Every player, with or without a room. VLC reports the end only after its output has emptied and can hang
        /// there. Rule A: its time repeats unchanged for what is left + 3 s. Rule B: no time and no buffering event
        /// for 30 s. Both only count while the video really plays, so a pause, a wait or a load never triggers them.
        /// </summary>
        private void UpdateEndWatch()
        {
            try
            {
                long now = Environment.TickCount64;
                long sinceLastCheck = now - _endWatchLastCheckTick;
                _endWatchLastCheckTick = now;
                var stream = _mediaManager?.ActiveStream;
                if (!ReferenceEquals(stream, _endWatchStream))
                {
                    _endWatchStream = stream;
                    _endWatchStillLogged = false;
                    _endWatchSinceTick = 0;
                }
                if (stream == null || sinceLastCheck > EndWatchMaxGapMs || !EndWatchMayRun(stream))
                {
                    _endWatchSinceTick = 0;
                    _endWatchStillLogged = false;
                    return;
                }
                if (_endWatchSinceTick == 0) _endWatchSinceTick = now;
                long eligibleMs = now - _endWatchSinceTick; // the clocks start again from here

                long length = GetPlaybackDurationMs();
                long position = stream.LastKnownTimeMs;
                if (length <= 0) return;
                long left = length - position;
                if (left > EndWatchLogWindowMs)
                {
                    _endWatchStillLogged = false;
                    return;
                }

                long standing = Math.Min(stream.StandingStillMs, eligibleMs);
                if (standing < EndWatchStillLogMs) _endWatchStillLogged = false;
                else if (!_endWatchStillLogged)
                {
                    _endWatchStillLogged = true;
                    EndLog($"VLC time stands still: position {position} ms of {length} ms, state {stream.VlcState}, buffering {stream.IsBuffering}, "
                        + $"still for {standing} ms, no sign of life for {Math.Min(stream.SilentMs, eligibleMs)} ms.");
                }

                if (left > EarlyEndToleranceMs) return;
                long steady = Math.Min(stream.SteadyStillMs, eligibleMs);
                long silent = Math.Min(stream.SilentMs, eligibleMs);
                // A: the time stands still while events keep coming (what is left no longer counts: VLC's clock can stop well short of the length although the video plays to the end).
                if (steady >= EndWatchSteadyExtraMs) stream.ReportMissedEnd("A", steady);
                else if (silent >= EndWatchSilentMs) stream.ReportMissedEnd("B", silent);
            }
            catch (Exception ex)
            {
                _pluginLog.Warning(ex, "[Media Player] End check failed.");
            }
        }

        /// <summary>Everything that must hold for the safety net to look at all. Raw VlcState: VLC 3.0.18 stays Playing while it buffers.</summary>
        private bool EndWatchMayRun(MediaPlayerCore.MediaObject stream)
        {
            if (_lastStreamIsLive || _mediaManager?.IsFFmpegPlaying == true || stream.EndClaimed) return false;
            if (stream.IsVlcBusy || stream.VlcState != LibVLCSharp.Shared.VLCState.Playing) return false;
            if (stream.IsPendingResumeSeek || stream.IsStartSeekPending) return false;
            if (_isResolvingMedia || _roomPendingLoadId != 0) return false;
            if (_isIntentionallyPaused || _roomHoldsPlayback || _roomStartPending || _roomJumpTargetMs != null) return false;
            if (YtDlpManager.IsSabrLocalFile(stream.SoundPath) && _ytDlpManager?.IsSabrDownloadActiveForPath(stream.SoundPath) == true) return false;
            return stream.PlayedMs > 0;
        }

        /// <summary>VLC's last time is often 5-9 s short of the real end, although the video played to the end.</summary>
        private const long EarlyEndToleranceMs = 15000;
        private const long EarlyEndProgressMs = 30000;
        private const int EarlyEndMaxReloads = 2;
        private string _earlyEndUrl = "";
        private int _earlyEndReloads;
        /// <summary>The last end was early again after all reloads.</summary>
        private bool _earlyEndGaveUp;

        /// <summary>
        /// Logs where a video ended. When it stopped well before its length (a lost connection that VLC reports as a
        /// normal end), loads it again from there and returns true. Touches no queue, watch history or room state,
        /// so the room and friends carry on.
        /// </summary>
        private bool TryContinueAfterEarlyEnd(string source)
        {
            _earlyEndGaveUp = false;
            var stream = _mediaManager?.ActiveStream;
            if (stream == null) return false;

            long lastPositionMs = stream.LastKnownTimeMs;
            long vlcLengthMs = stream.Length;
            long youTubeLengthMs = (long)(_currentMediaDurationMs ?? 0);
            long lengthMs = vlcLengthMs > 0 ? vlcLengthMs : youTubeLengthMs;
            long missingMs = lengthMs > 0 ? lengthMs - lastPositionMs : 0;
            bool early = missingMs > EarlyEndToleranceMs;

            // Never the stream address: it can carry keys.
            string line = $"[Media Player] Video ended at {FormatEndTime(lastPositionMs)} (VLC length {FormatEndTime(vlcLengthMs)}, YouTube length {FormatEndTime(youTubeLengthMs)})";
            if (early) _pluginLog.Warning(line);
            else _pluginLog.Info(line);

            string url = _lastStreamURL ?? "";
            if (!early || string.IsNullOrEmpty(url) || _lastStreamIsLive || source == "Emulation"
                || _lastStreamObject == null || YtDlpManager.IsSabrLocalFile(stream.SoundPath))
            {
                return false;
            }

            if (url != _earlyEndUrl || stream.PlayedMs >= EarlyEndProgressMs)
            {
                _earlyEndReloads = 0; // another video, or it really played for a while (seeks do not count)
            }
            _earlyEndUrl = url;
            if (_earlyEndReloads >= EarlyEndMaxReloads)
            {
                _pluginLog.Warning("[Media Player] Video keeps ending early; treating it as finished.");
                _earlyEndGaveUp = true;
                return false;
            }

            _earlyEndReloads++;
            _pluginLog.Warning($"[Media Player] Video ended early (reload {_earlyEndReloads} of {EarlyEndMaxReloads}); continuing from {FormatEndTime(lastPositionMs)}.");
            // shareToRoom false: nothing is sent to the room. ReloadMedia aligns the load with the room itself
            // (in a room the start jumps to the room's current time; alone it continues where it stopped).
            ReloadMedia(url, (int)Math.Max(0, lastPositionMs), shareToRoom: false);
            return true;
        }

        private static string FormatEndTime(long ms)
            => ms <= 0 ? "0:00" : TimeSpan.FromMilliseconds(ms).ToString(ms >= 3600000 ? @"h\:mm\:ss" : @"m\:ss");

        /// <summary>A friend pressed Play after their own pause: jump once to the host's time.</summary>
        private void OnLocalResumeForRoomSync()
        {
            var state = _roomState;
            if (_roomSync == null || state == null || IsRoomHost || state.Phase != "playing" || !IsLocalStreamFor(state)) return;
            _roomPausedByRoom = false;
            _roomLastJumpAt = DateTime.MinValue; // "jump once on resume" is not held back by an earlier jump
            _roomJumpUnjudged = false;
            _roomJumpMisses = 0;
            ApplyRoomPlaying(state);
        }

        // ---------- host: status icons above friends' heads ----------

        private void DrawRoomSyncHeadIcons()
        {
            var state = _roomState;
            if (_roomSync == null || state == null || state.Phase != "waiting" || !IsRoomHost) return;
            if (_roomMembersLoadId != state.LoadId || _roomMembers.Count == 0) return;

            try
            {
                var statusByHash = new Dictionary<string, string>();
                foreach (var member in _roomMembers)
                {
                    if (!string.IsNullOrEmpty(member.PlayerHash)) statusByHash[member.PlayerHash] = member.Status;
                }

                var drawList = ImGui.GetBackgroundDrawList(ImGui.GetMainViewport());
                var local = _objectTable[0];
                foreach (var obj in _objectTable)
                {
                    if (obj is not Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter pc) continue;
                    if (local != null && obj.Address == local.Address) continue;

                    string hash = ComputePlayerIdHash(pc.Name.TextValue, pc.CurrentWorld.RowId);
                    if (!statusByHash.TryGetValue(hash, out var status)) continue;

                    if (!TryGetRoomIconPosition(pc, out var screen)) continue;
                    DrawRoomStatusIcon(drawList, screen, status);
                }
            }
            catch (Exception ex)
            {
                _pluginLog.Warning(ex, "[RoomSync] Could not draw status icons.");
                _roomMembers = new List<RoomSyncMember>(); // don't retry every frame
            }
        }

        /// <summary>Just above the player's name; with a hidden or unknown name tag, still near it.</summary>
        private unsafe bool TryGetRoomIconPosition(Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter pc, out Vector2 position)
        {
            if (TryGetNameTagTop(pc.Address, out var top))
            {
                // The game's UI coordinates do not include the game window's position.
                position = ImGui.GetMainViewport().Pos + top - new Vector2(0f, RoomSyncHeadIconAboveName);
                return true;
            }

            // WorldToScreen results already include the window's position.
            var gameObject = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)pc.Address;
            if (gameObject != null)
            {
                var tagBottom = new FFXIVClientStructs.FFXIV.Common.Math.Vector3();
                gameObject->GetNamePlateWorldPosition(&tagBottom);
                if (_gameGui.WorldToScreen(tagBottom, out position))
                {
                    position.Y -= RoomSyncHeadIconAboveTagBottom;
                    return true;
                }
            }

            return _gameGui.WorldToScreen(pc.Position + new Vector3(0f, RoomSyncHeadIconHeight, 0f), out position);
        }

        /// <summary>Top centre of the text of this player's visible name tag, in game UI coordinates.</summary>
        private unsafe bool TryGetNameTagTop(nint playerAddress, out Vector2 top)
        {
            top = default;
            var framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
            var uiModule = framework == null ? null : framework->GetUIModule();
            var ui3d = uiModule == null ? null : uiModule->GetUI3DModule();
            var addon = (FFXIVClientStructs.FFXIV.Client.UI.AddonNamePlate*)_gameGui.GetAddonByName("NamePlate", 1).Address;
            if (ui3d == null || addon == null || !addon->IsVisible || addon->NamePlateObjectArray == null) return false;

            var infos = ui3d->NamePlateObjectInfoPointers;
            for (int i = 0; i < ui3d->NamePlateObjectInfoCount && i < infos.Length; i++)
            {
                var info = infos[i].Value;
                if (info == null || (nint)info->GameObject != playerAddress) continue;

                int index = info->NamePlateIndex;
                if (index >= FFXIVClientStructs.FFXIV.Client.UI.AddonNamePlate.NumNamePlateObjects) return false;
                var plate = addon->NamePlateObjectArray + index;
                var root = plate->RootComponentNode;
                var name = plate->NameContainer;
                if (root == null || name == null || !root->AtkResNode.IsVisible() || !name->IsVisible()) return false;

                // The node scales around its origin. The text sits at the bottom of its container, so tags
                // with more lines (title, company) reach further up.
                var node = root->AtkResNode;
                float x = node.X + node.OriginX * (1f - node.ScaleX) + (name->X + name->Width / 2f) * node.ScaleX;
                float y = node.Y + node.OriginY * (1f - node.ScaleY) + (name->Y + name->Height - plate->TextH) * node.ScaleY;
                top = new Vector2(x, y);
                return true;
            }
            return false;
        }

        private static void DrawRoomStatusIcon(ImDrawListPtr drawList, Vector2 c, string status)
        {
            const float radius = 11f;
            drawList.AddCircleFilled(c, radius + 4f, ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.55f)), 24);

            switch (status)
            {
                case "ready":
                {
                    uint green = ImGui.ColorConvertFloat4ToU32(new Vector4(0.35f, 0.95f, 0.45f, 1f));
                    drawList.AddLine(c + new Vector2(-6f, 0f), c + new Vector2(-2f, 5f), green, 3f);
                    drawList.AddLine(c + new Vector2(-2f, 5f), c + new Vector2(7f, -6f), green, 3f);
                    break;
                }
                case "error":
                {
                    uint red = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.35f, 0.35f, 1f));
                    drawList.AddLine(c + new Vector2(-6f, -6f), c + new Vector2(6f, 6f), red, 3f);
                    drawList.AddLine(c + new Vector2(6f, -6f), c + new Vector2(-6f, 6f), red, 3f);
                    break;
                }
                default:
                {
                    // Loading circle: a rotating 3/4 arc.
                    uint white = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.95f));
                    float start = (float)(Environment.TickCount64 % 1000 / 1000.0 * Math.PI * 2.0);
                    const int segments = 12;
                    const float arc = MathF.PI * 1.5f;
                    for (int i = 0; i < segments; i++)
                    {
                        float a0 = start + arc * i / segments;
                        float a1 = start + arc * (i + 1) / segments;
                        drawList.AddLine(
                            c + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * radius,
                            c + new Vector2(MathF.Cos(a1), MathF.Sin(a1)) * radius,
                            white, 3f);
                    }
                    break;
                }
            }
        }
    }
}
