using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;

namespace XivMediaPlayer.Networking
{
    /// <summary>One player's load status, sent only to the host while the room waits.</summary>
    public sealed class RoomSyncMember
    {
        public string PlayerHash { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty; // loading | ready | error
    }

    /// <summary>
    /// Any message from the sync server (fork: NhaUwU). Fields not used by a message type stay empty.
    /// See PROTOCOL.md in github.com/mrbjnb/XivMediaPlayer-Server.
    /// </summary>
    public sealed class RoomSyncMessage
    {
        public string Type { get; set; } = string.Empty;
        // welcome / state
        public long ServerTime { get; set; }
        public int LoadId { get; set; }
        public string Url { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public double? DurationMs { get; set; }
        public string? PlaylistJson { get; set; }
        public string HostOwnerId { get; set; } = string.Empty;
        public string Phase { get; set; } = "idle"; // idle | waiting | playing | paused
        public long PositionMs { get; set; }
        public long AtServerMs { get; set; }
        public string? ClientId { get; set; }
        // members
        public List<RoomSyncMember>? Members { get; set; }
        // error
        public string? Code { get; set; }
        public string? Message { get; set; }
        // pong
        public long? T1 { get; set; }
        public long? T2 { get; set; }

        public bool IsState => Type == "state" || Type == "welcome";
    }

    /// <summary>
    /// Live connection to this fork's sync server for one area (location key):
    /// WebSocket messages plus clock sync (ping, keep the lowest round trip of the last 8).
    /// Messages are queued; the plugin reads them on the framework thread with TryDequeue.
    /// </summary>
    public sealed class RoomSyncClient : IDisposable
    {
        private const int MaxClockSamples = 8;
        private const int FastPingSamples = 5;
        private static readonly TimeSpan FastPingInterval = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan SlowPingInterval = TimeSpan.FromSeconds(30);
        private static readonly int[] ReconnectDelaysSeconds = { 2, 5, 10, 30 };

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        private readonly Uri _uri;
        private readonly IPluginLog _log;
        private readonly CancellationTokenSource _cts = new();
        private readonly ConcurrentQueue<RoomSyncMessage> _incoming = new();
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly object _clockLock = new();
        private readonly List<(long Rtt, double Offset)> _clockSamples = new();
        private ClientWebSocket? _socket;
        private double _clockOffsetMs;
        private int _clockSampleCount;
        private bool _disposed;

        public string LocationKey { get; }
        public bool IsConnected => _socket?.State == WebSocketState.Open;
        public bool HasClock { get; private set; }
        public long LastRoundTripMs { get; private set; }

        public RoomSyncClient(string serverUrl, string locationKey, string ownerId, string playerHash, IPluginLog log)
        {
            LocationKey = locationKey;
            _log = log;

            string baseUrl = serverUrl.Trim().TrimEnd('/');
            if (baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) baseUrl = "wss://" + baseUrl.Substring(8);
            else if (baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) baseUrl = "ws://" + baseUrl.Substring(7);

            _uri = new Uri($"{baseUrl}/api/rooms/{Uri.EscapeDataString(locationKey)}/sync"
                + $"?ownerId={Uri.EscapeDataString(ownerId)}&player={Uri.EscapeDataString(playerHash)}");

            _ = Task.Run(RunAsync);
        }

        /// <summary>Server clock now (ms), using the measured offset.</summary>
        public long SharedNowMs
        {
            get
            {
                double offset;
                lock (_clockLock) offset = _clockOffsetMs;
                return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + (long)Math.Round(offset);
            }
        }

        public bool TryDequeue(out RoomSyncMessage message)
        {
            if (_incoming.TryDequeue(out var next))
            {
                message = next;
                return true;
            }
            message = null!;
            return false;
        }

        public void Send(object message)
        {
            if (_disposed) return;
            string json = JsonSerializer.Serialize(message, JsonOptions);
            _ = SendTextAsync(json);
        }

        private async Task SendTextAsync(string json)
        {
            var socket = _socket;
            if (socket == null || socket.State != WebSocketState.Open) return;
            try
            {
                await _sendLock.WaitAsync(_cts.Token).ConfigureAwait(false);
                try
                {
                    var bytes = Encoding.UTF8.GetBytes(json);
                    await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _cts.Token).ConfigureAwait(false);
                }
                finally
                {
                    _sendLock.Release();
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException || ex is ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                _log.Warning(ex, "[RoomSync] Send failed.");
            }
        }

        private async Task RunAsync()
        {
            int attempt = 0;
            while (!_cts.IsCancellationRequested)
            {
                var socket = new ClientWebSocket();
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                // Notice a dead connection: close it if a ping goes unanswered (the server's edge answers them).
                socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(15);
                _socket = socket;
                try
                {
                    await socket.ConnectAsync(_uri, _cts.Token).ConfigureAwait(false);
                    _log.Information($"[RoomSync] Connected to {LocationKey}.");
                    attempt = 0;
                    lock (_clockLock) { _clockSamples.Clear(); _clockSampleCount = 0; }

                    // The ping loop ends with this connection, not up to 30 s later.
                    using var connection = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                    var pingTask = PingLoopAsync(socket, connection.Token);
                    try
                    {
                        await ReceiveLoopAsync(socket).ConfigureAwait(false);
                    }
                    finally
                    {
                        connection.Cancel();
                        await pingTask.ConfigureAwait(false);
                    }
                }
                // Only when we are closing: a keep-alive timeout also cancels the receive, and must reconnect.
                catch (OperationCanceledException) when (_cts.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _log.Warning($"[RoomSync] Connection to {LocationKey} failed: {ex.Message}");
                }
                finally
                {
                    try { socket.Dispose(); } catch { }
                }

                if (_cts.IsCancellationRequested) break;
                int delay = ReconnectDelaysSeconds[Math.Min(attempt, ReconnectDelaysSeconds.Length - 1)];
                attempt++;
                try { await Task.Delay(TimeSpan.FromSeconds(delay), _cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        private async Task ReceiveLoopAsync(ClientWebSocket socket)
        {
            var buffer = new byte[16 * 1024];
            using var message = new System.IO.MemoryStream();
            bool oversized = false;
            while (socket.State == WebSocketState.Open && !_cts.IsCancellationRequested)
            {
                WebSocketReceiveResult result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    _log.Information($"[RoomSync] Server closed {LocationKey}: {result.CloseStatus} {result.CloseStatusDescription}");
                    return;
                }

                if (!oversized)
                {
                    message.Write(buffer, 0, result.Count);
                    if (message.Length > 256 * 1024) oversized = true; // refuse oversized messages
                }
                if (!result.EndOfMessage) continue;

                if (!oversized)
                {
                    HandleMessage(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length));
                }
                message.SetLength(0);
                oversized = false;
            }
        }

        private void HandleMessage(string json)
        {
            RoomSyncMessage? message;
            try
            {
                message = JsonSerializer.Deserialize<RoomSyncMessage>(json, JsonOptions);
            }
            catch (Exception ex)
            {
                _log.Warning($"[RoomSync] Bad message: {ex.Message}");
                return;
            }
            if (message == null) return;

            if (message.Type == "pong")
            {
                HandlePong(message);
                return;
            }
            // Until the first pong, the server's own time in the message is the best clock there is.
            if (!HasClock && message.ServerTime > 0)
            {
                lock (_clockLock) _clockOffsetMs = message.ServerTime - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
            _incoming.Enqueue(message);
        }

        /// <summary>NTP-style: rtt = t3 − t1, offset = t2 + rtt/2 − t3. Keep the lowest rtt of the last 8.</summary>
        private void HandlePong(RoomSyncMessage message)
        {
            if (message.T1 == null || message.T2 == null) return;
            long t3 = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long rtt = t3 - message.T1.Value;
            if (rtt < 0 || rtt > 30_000) return;
            double offset = message.T2.Value + rtt / 2.0 - t3;

            lock (_clockLock)
            {
                _clockSamples.Add((rtt, offset));
                if (_clockSamples.Count > MaxClockSamples) _clockSamples.RemoveAt(0);
                var best = _clockSamples.OrderBy(s => s.Rtt).First();
                _clockOffsetMs = best.Offset;
                _clockSampleCount++;
                LastRoundTripMs = best.Rtt;
                HasClock = true;
            }
        }

        private async Task PingLoopAsync(ClientWebSocket socket, CancellationToken connection)
        {
            try
            {
                while (socket.State == WebSocketState.Open && !connection.IsCancellationRequested)
                {
                    long t1 = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    await SendTextAsync(JsonSerializer.Serialize(new { type = "ping", t1 }, JsonOptions)).ConfigureAwait(false);

                    int samples;
                    lock (_clockLock) samples = _clockSampleCount;
                    var wait = samples < FastPingSamples ? FastPingInterval : SlowPingInterval;
                    await Task.Delay(wait, connection).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _log.Warning(ex, "[RoomSync] Ping loop stopped.");
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts.Cancel(); } catch { }
            var socket = _socket;
            if (socket != null && socket.State == WebSocketState.Open)
            {
                try
                {
                    _ = socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "leaving", CancellationToken.None);
                }
                catch { }
            }
        }
    }
}
