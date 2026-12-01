using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using WiwiWidget.Models;

namespace WiwiWidget.Services
{
    public enum ConnectionState
    {
        Unconfigured,
        Connecting,
        Connected,
        Reconnecting,
        AuthError,
    }

    public sealed record StreamStatusEventArgs(ConnectionState State, string Detail);
    public sealed record NtfyMessageReceivedEventArgs(NtfyMessage Message, bool ShouldNotify);
    public sealed record ConnectionTestResult(bool Success, string Summary, NtfyMessage? LatestMessage);
    public sealed record HistoryFetchResult(bool Success, string Summary, IReadOnlyList<NtfyMessage> Messages);

    public sealed class NtfyStreamService : IDisposable
    {
        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan LineReadWatchdogTimeout = TimeSpan.FromSeconds(90);
        private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan HistoryFetchTimeout = TimeSpan.FromSeconds(15);
        private static readonly int[] BackoffSeconds = [2, 5, 10, 20, 30];

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
        };

        private readonly HttpClient _streamClient;
        private readonly HttpClient _testClient;
        private readonly object _sync = new();

        private CancellationTokenSource? _loopCts;
        private CancellationTokenSource? _reconnectSignalCts;
        private Task? _loopTask;

        private string _serverUrl = AppConfig.DefaultServerUrl;
        private string _topic = string.Empty;
        private string _accessToken = string.Empty;
        private string? _lastMessageId;
        private DateTime _lastNetworkSignalUtc = DateTime.MinValue;
        private bool _disposed;

        public event Action<StreamStatusEventArgs>? StatusChanged;
        public event Action<NtfyMessageReceivedEventArgs>? MessageReceived;

        public NtfyStreamService()
        {
            _streamClient = new HttpClient
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            _streamClient.DefaultRequestHeaders.UserAgent.ParseAdd("Wiwimessage/1.0");

            _testClient = new HttpClient
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            _testClient.DefaultRequestHeaders.UserAgent.ParseAdd("Wiwimessage/1.0");

            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
            NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        }

        public void StartOrRestart(AppConfig config)
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _serverUrl = config.ServerUrl.Trim().TrimEnd('/');
                _topic = config.Topic.Trim();
                _accessToken = config.AccessToken ?? string.Empty;
                _lastMessageId = config.LastMessageId;

                CancelLoopLocked();

                if (string.IsNullOrWhiteSpace(_topic) || string.IsNullOrWhiteSpace(_serverUrl))
                {
                    EmitStatus(ConnectionState.Unconfigured, "Not configured — open Settings to set your ntfy topic.");
                    return;
                }

                _loopCts = new CancellationTokenSource();
                CancellationToken token = _loopCts.Token;
                _loopTask = Task.Run(() => RunLoopAsync(token), token);
            }
        }

        public void ForceRefresh()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                if (string.IsNullOrWhiteSpace(_topic) || string.IsNullOrWhiteSpace(_serverUrl))
                {
                    EmitStatus(ConnectionState.Unconfigured, "Not configured — open Settings to set your ntfy topic.");
                    return;
                }

                CancelLoopLocked();
                _loopCts = new CancellationTokenSource();
                CancellationToken token = _loopCts.Token;
                _loopTask = Task.Run(() => RunLoopAsync(token), token);
            }
        }

        public async Task<ConnectionTestResult> TestConnectionAsync(
            string serverUrl,
            string topic,
            string accessToken,
            CancellationToken cancellationToken)
        {
            string trimmedServer = serverUrl.Trim().TrimEnd('/');
            string trimmedTopic = topic.Trim();

            if (string.IsNullOrWhiteSpace(trimmedServer) || string.IsNullOrWhiteSpace(trimmedTopic))
            {
                return new ConnectionTestResult(false, "Server URL and Topic are required.", null);
            }

            if (!Uri.TryCreate(trimmedServer, UriKind.Absolute, out Uri? baseUri)
                || (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp))
            {
                return new ConnectionTestResult(false, "Server URL must start with https:// or http://.", null);
            }

            string url = BuildUrl(trimmedServer, trimmedTopic, poll: true);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TestTimeout);

            try
            {
                using var request = CreateRequest(url, accessToken);
                using HttpResponseMessage response = await _testClient
                    .SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                    .ConfigureAwait(false);

                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    return new ConnectionTestResult(
                        false,
                        $"Authentication failed ({(int)response.StatusCode} {response.ReasonPhrase}). Check your Access Token.",
                        null);
                }

                if (!response.IsSuccessStatusCode)
                {
                    return new ConnectionTestResult(
                        false,
                        $"Server returned {(int)response.StatusCode} {response.ReasonPhrase}.",
                        null);
                }

                string body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                NtfyMessage? latest = null;
                foreach (string rawLine in body.Split('\n'))
                {
                    NtfyMessage? parsed = TryParseLine(rawLine);
                    if (parsed is not null && parsed.EffectiveEvent == "message" && parsed.Message is not null)
                    {
                        latest = parsed;
                    }
                }

                if (latest is null)
                {
                    return new ConnectionTestResult(true, "Connected — no messages on this topic yet.", null);
                }

                string preview = latest.Message!.Length > 60
                    ? latest.Message[..60] + "…"
                    : latest.Message;

                return new ConnectionTestResult(true, $"Connected! Latest: \"{preview}\"", latest);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new ConnectionTestResult(false, "Connection timed out after 10 seconds.", null);
            }
            catch (Exception ex)
            {
                return new ConnectionTestResult(false, $"Connection error: {ex.Message}", null);
            }
        }

        public async Task<HistoryFetchResult> FetchHistoryAsync(
            string serverUrl,
            string topic,
            string accessToken,
            CancellationToken cancellationToken)
        {
            if (_disposed)
            {
                return new HistoryFetchResult(false, "Service disposed.", Array.Empty<NtfyMessage>());
            }

            string trimmedServer = serverUrl.Trim().TrimEnd('/');
            string trimmedTopic = topic.Trim();

            if (string.IsNullOrWhiteSpace(trimmedServer) || string.IsNullOrWhiteSpace(trimmedTopic))
            {
                return new HistoryFetchResult(false, "Server URL and Topic are required.", Array.Empty<NtfyMessage>());
            }

            if (!Uri.TryCreate(trimmedServer, UriKind.Absolute, out Uri? baseUri)
                || (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp))
            {
                return new HistoryFetchResult(false, "Server URL must start with https:// or http://.", Array.Empty<NtfyMessage>());
            }

            string url = BuildHistoryUrl(trimmedServer, trimmedTopic);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(HistoryFetchTimeout);

            try
            {
                using var request = CreateRequest(url, accessToken);
                using HttpResponseMessage response = await _testClient
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                    .ConfigureAwait(false);

                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    return new HistoryFetchResult(
                        false,
                        $"Authentication failed ({(int)response.StatusCode}). Check your Access Token.",
                        Array.Empty<NtfyMessage>());
                }

                if (!response.IsSuccessStatusCode)
                {
                    return new HistoryFetchResult(
                        false,
                        $"Server returned {(int)response.StatusCode} {response.ReasonPhrase}.",
                        Array.Empty<NtfyMessage>());
                }

                var messages = new List<NtfyMessage>();
                using Stream stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
                using var reader = new StreamReader(stream);

                while (!timeoutCts.Token.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false);
                    if (line is null)
                    {
                        break;
                    }

                    NtfyMessage? parsed = TryParseLine(line);
                    if (parsed is not null && parsed.EffectiveEvent == "message" && parsed.Message is not null)
                    {
                        messages.Add(parsed);
                    }
                }

                return new HistoryFetchResult(true, $"Fetched {messages.Count} message(s) from server.", messages);
            }
            catch (ObjectDisposedException)
            {
                return new HistoryFetchResult(false, "Request canceled.", Array.Empty<NtfyMessage>());
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new HistoryFetchResult(false, "History sync timed out after 15 seconds.", Array.Empty<NtfyMessage>());
            }
            catch (OperationCanceledException)
            {
                return new HistoryFetchResult(false, "History sync canceled.", Array.Empty<NtfyMessage>());
            }
            catch (Exception ex)
            {
                return new HistoryFetchResult(false, $"History sync failed: {ex.Message}", Array.Empty<NtfyMessage>());
            }
        }

        public static string BuildHistoryUrl(string serverUrl, string topic)
        {
            string cleanServer = serverUrl.Trim().TrimEnd('/');
            string encodedTopic = Uri.EscapeDataString(topic.Trim());
            return $"{cleanServer}/{encodedTopic}/json?poll=1&since=all";
        }

        private async Task RunLoopAsync(CancellationToken loopToken)
        {
            int attempt = 0;

            while (!loopToken.IsCancellationRequested)
            {
                string serverUrl;
                string topic;
                string accessToken;
                CancellationTokenSource reconnectSignal;

                lock (_sync)
                {
                    serverUrl = _serverUrl;
                    topic = _topic;
                    accessToken = _accessToken;
                    _reconnectSignalCts?.Dispose();
                    _reconnectSignalCts = new CancellationTokenSource();
                    reconnectSignal = _reconnectSignalCts;
                }

                if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out Uri? baseUri)
                    || (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp))
                {
                    EmitStatus(ConnectionState.AuthError, "Invalid Server URL. Open Settings to fix.");
                    return;
                }

                EmitStatus(
                    attempt == 0 ? ConnectionState.Connecting : ConnectionState.Reconnecting,
                    attempt == 0 ? "Connecting to ntfy..." : $"Reconnecting (attempt {attempt + 1})...");

                string url = BuildUrl(serverUrl, topic, poll: false);
                bool receivedValidFrame = false;

                using var cycleCts = CancellationTokenSource.CreateLinkedTokenSource(loopToken, reconnectSignal.Token);

                try
                {
                    using var request = CreateRequest(url, accessToken);
                    using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cycleCts.Token);
                    connectCts.CancelAfter(ConnectTimeout);

                    using HttpResponseMessage response = await _streamClient
                        .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, connectCts.Token)
                        .ConfigureAwait(false);

                    if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        EmitStatus(
                            ConnectionState.AuthError,
                            $"Auth error ({(int)response.StatusCode}). Check your token in Settings.");
                        return;
                    }

                    if (response.StatusCode == HttpStatusCode.NotFound)
                    {
                        EmitStatus(
                            ConnectionState.AuthError,
                            "Topic or server endpoint not found (404). Check Settings.");
                        return;
                    }

                    response.EnsureSuccessStatusCode();

                    using Stream stream = await response.Content
                        .ReadAsStreamAsync(cycleCts.Token)
                        .ConfigureAwait(false);
                    using var reader = new StreamReader(stream);

                    while (!cycleCts.Token.IsCancellationRequested)
                    {
                        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cycleCts.Token);
                        readCts.CancelAfter(LineReadWatchdogTimeout);

                        string? line = await reader.ReadLineAsync(readCts.Token).ConfigureAwait(false);
                        if (line is null)
                        {
                            // Server closed the stream; reconnect.
                            break;
                        }

                        NtfyMessage? parsed = TryParseLine(line);
                        if (parsed is null)
                        {
                            continue;
                        }

                        receivedValidFrame = true;
                        attempt = 0;

                        string evt = parsed.EffectiveEvent;
                        if (evt is "open" or "keepalive")
                        {
                            EmitStatus(ConnectionState.Connected, $"Live on {topic}");
                        }
                        else if (evt == "message" && parsed.Message is not null)
                        {
                            EmitStatus(ConnectionState.Connected, $"Live on {topic}");
                            HandleMessageFrame(parsed);
                        }
                    }
                }
                catch (OperationCanceledException) when (loopToken.IsCancellationRequested)
                {
                    return;
                }
                catch (OperationCanceledException) when (reconnectSignal.IsCancellationRequested)
                {
                    attempt = 0;
                    continue;
                }
                catch (Exception ex)
                {
                    if (receivedValidFrame)
                    {
                        attempt = 0;
                    }

                    EmitStatus(ConnectionState.Reconnecting, $"Connection interrupted ({ex.Message}). Retrying...");
                }

                if (loopToken.IsCancellationRequested)
                {
                    return;
                }

                int delaySeconds = BackoffSeconds[Math.Min(attempt, BackoffSeconds.Length - 1)];
                attempt++;

                EmitStatus(ConnectionState.Reconnecting, $"Reconnecting in {delaySeconds}s...");

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cycleCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (loopToken.IsCancellationRequested)
                {
                    return;
                }
                catch (OperationCanceledException)
                {
                    // Reconnect signal fired (e.g., wake from sleep or network restored).
                    attempt = 0;
                }
            }
        }

        private void HandleMessageFrame(NtfyMessage message)
        {
            string messageKey = !string.IsNullOrEmpty(message.Id)
                ? message.Id
                : $"{message.Time}:{message.Message}";

            bool shouldNotify;
            lock (_sync)
            {
                if (string.IsNullOrEmpty(_lastMessageId))
                {
                    // Initial catchup on first-ever launch or right after topic/server change:
                    // show the latest message on the widget without firing a stale notification.
                    _lastMessageId = messageKey;
                    shouldNotify = false;
                }
                else if (string.Equals(_lastMessageId, messageKey, StringComparison.Ordinal))
                {
                    // Duplicate message already displayed.
                    return;
                }
                else
                {
                    _lastMessageId = messageKey;
                    shouldNotify = true;
                }
            }

            MessageReceived?.Invoke(new NtfyMessageReceivedEventArgs(message, shouldNotify));
        }

        private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
            {
                TriggerImmediateReconnect();
            }
        }

        private void OnNetworkChanged(object? sender, NetworkAvailabilityEventArgs e)
        {
            if (e.IsAvailable)
            {
                TriggerImmediateReconnect();
            }
        }

        private void OnNetworkAddressChanged(object? sender, EventArgs e)
        {
            TriggerImmediateReconnect();
        }

        private void TriggerImmediateReconnect()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                DateTime now = DateTime.UtcNow;
                if ((now - _lastNetworkSignalUtc) < TimeSpan.FromSeconds(3))
                {
                    return;
                }

                _lastNetworkSignalUtc = now;
                try
                {
                    _reconnectSignalCts?.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        private void CancelLoopLocked()
        {
            try
            {
                _loopCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            _loopCts?.Dispose();
            _loopCts = null;

            try
            {
                _reconnectSignalCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            _reconnectSignalCts?.Dispose();
            _reconnectSignalCts = null;
        }

        private void EmitStatus(ConnectionState state, string detail)
        {
            StatusChanged?.Invoke(new StreamStatusEventArgs(state, detail));
        }

        public static string BuildUrl(string serverUrl, string topic, bool poll)
        {
            string cleanServer = serverUrl.Trim().TrimEnd('/');
            string encodedTopic = Uri.EscapeDataString(topic.Trim());
            return poll
                ? $"{cleanServer}/{encodedTopic}/json?poll=1&since=latest"
                : $"{cleanServer}/{encodedTopic}/json?since=latest";
        }

        public static NtfyMessage? TryParseLine(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<NtfyMessage>(line, JsonOptions);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static HttpRequestMessage CreateRequest(string url, string accessToken)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(accessToken))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.Trim());
            }

            return request;
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                CancelLoopLocked();
            }

            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
            NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;

            _streamClient.Dispose();
            _testClient.Dispose();
        }
    }
}
