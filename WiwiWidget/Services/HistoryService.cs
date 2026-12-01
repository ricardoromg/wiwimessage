using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WiwiWidget.Models;

namespace WiwiWidget.Services
{
    public sealed class HistoryService : IDisposable
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
        };

        private readonly string _historyDir;
        private readonly string _historyPath;
        private readonly object _sync = new();
        private readonly SemaphoreSlim _ioLock = new(1, 1);

        private string _serverUrl = string.Empty;
        private string _topic = string.Empty;
        private long? _clearedBeforeUnixTime;
        private readonly HashSet<string> _deletedIds = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HistoryEntry> _entriesById = new(StringComparer.Ordinal);
        private List<HistoryEntry> _sortedEntries = new();
        private bool _savePending;
        private bool _saveLoopRunning;
        private bool _disposed;

        public event Action? HistoryChanged;

        public HistoryService(string? configDirOverride = null)
        {
            _historyDir = string.IsNullOrWhiteSpace(configDirOverride)
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Wiwimessage")
                : configDirOverride;

            _historyPath = Path.Combine(_historyDir, "history.json");
        }

        public void Load(string serverUrl, string topic)
        {
            string normServer = NormalizeServerUrl(serverUrl);
            string normTopic = NormalizeTopic(topic);

            HistoryStoreData? loaded = null;
            if (File.Exists(_historyPath))
            {
                try
                {
                    using FileStream fs = File.OpenRead(_historyPath);
                    loaded = JsonSerializer.Deserialize<HistoryStoreData>(fs, JsonOptions);
                }
                catch (JsonException)
                {
                    BackupCorruptHistory();
                }
                catch (IOException)
                {
                }
            }

            lock (_sync)
            {
                _serverUrl = normServer;
                _topic = normTopic;
                _entriesById.Clear();
                _deletedIds.Clear();
                _clearedBeforeUnixTime = null;

                if (loaded is not null
                    && string.Equals(NormalizeServerUrl(loaded.ServerUrl), normServer, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(NormalizeTopic(loaded.Topic), normTopic, StringComparison.Ordinal))
                {
                    _clearedBeforeUnixTime = loaded.ClearedBeforeUnixTime;
                    if (loaded.DeletedIds is not null)
                    {
                        foreach (string deletedId in loaded.DeletedIds)
                        {
                            if (!string.IsNullOrEmpty(deletedId))
                            {
                                _deletedIds.Add(deletedId);
                            }
                        }
                    }

                    if (loaded.Entries is not null)
                    {
                        foreach (HistoryEntry entry in loaded.Entries)
                        {
                            if (entry is null || string.IsNullOrEmpty(entry.Id) || _deletedIds.Contains(entry.Id))
                            {
                                continue;
                            }

                            _entriesById[entry.Id] = entry;
                        }
                    }
                }

                RebuildSortedLocked();
            }
        }

        public IReadOnlyList<HistoryEntry> GetSnapshot()
        {
            lock (_sync)
            {
                return _sortedEntries.ToArray();
            }
        }

        public void SeedFromCachedLastMessage(AppConfig config)
        {
            if (string.IsNullOrWhiteSpace(config.Topic) || string.IsNullOrEmpty(config.LastMessageText))
            {
                return;
            }

            long sentTime = config.LastMessageUnixTime.HasValue && config.LastMessageUnixTime.Value > 0
                ? config.LastMessageUnixTime.Value
                : DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            string id = !string.IsNullOrEmpty(config.LastMessageId)
                ? config.LastMessageId
                : $"{sentTime}:{config.LastMessageText}";

            var entry = new HistoryEntry
            {
                Id = id,
                SentUnixTime = sentTime,
                Title = string.IsNullOrWhiteSpace(config.LastMessageTitle) ? null : config.LastMessageTitle.Trim(),
                Message = config.LastMessageText,
            };

            bool changed = false;
            lock (_sync)
            {
                if (!MatchesConnectionLocked(config.ServerUrl, config.Topic))
                {
                    return;
                }

                if (_clearedBeforeUnixTime.HasValue && entry.SentUnixTime <= _clearedBeforeUnixTime.Value)
                {
                    return;
                }

                if (_deletedIds.Contains(entry.Id))
                {
                    return;
                }

                if (!_entriesById.ContainsKey(entry.Id))
                {
                    _entriesById[entry.Id] = entry;
                    RebuildSortedLocked();
                    changed = true;
                }
            }

            if (changed)
            {
                ScheduleSave();
                HistoryChanged?.Invoke();
            }
        }

        public void AddOrUpdate(string serverUrl, string topic, NtfyMessage message)
        {
            if (message.Message is null)
            {
                return;
            }

            HistoryEntry entry = ToEntry(message);
            bool changed = false;

            lock (_sync)
            {
                if (!MatchesConnectionLocked(serverUrl, topic))
                {
                    return;
                }

                if (!_entriesById.TryGetValue(entry.Id, out HistoryEntry? existing) || existing != entry)
                {
                    _entriesById[entry.Id] = entry;
                    RebuildSortedLocked();
                    changed = true;
                }
            }

            if (changed)
            {
                ScheduleSave();
                HistoryChanged?.Invoke();
            }
        }

        public int MergeBatch(string serverUrl, string topic, IEnumerable<NtfyMessage> messages)
        {
            int addedOrUpdated = 0;

            lock (_sync)
            {
                if (!MatchesConnectionLocked(serverUrl, topic))
                {
                    return 0;
                }

                foreach (NtfyMessage message in messages)
                {
                    if (message.Message is null)
                    {
                        continue;
                    }

                    HistoryEntry entry = ToEntry(message);
                    if (_clearedBeforeUnixTime.HasValue && entry.SentUnixTime <= _clearedBeforeUnixTime.Value)
                    {
                        continue;
                    }

                    if (_deletedIds.Contains(entry.Id))
                    {
                        continue;
                    }

                    if (!_entriesById.TryGetValue(entry.Id, out HistoryEntry? existing) || existing != entry)
                    {
                        _entriesById[entry.Id] = entry;
                        addedOrUpdated++;
                    }
                }

                if (addedOrUpdated > 0)
                {
                    RebuildSortedLocked();
                }
            }

            if (addedOrUpdated > 0)
            {
                ScheduleSave();
                HistoryChanged?.Invoke();
            }

            return addedOrUpdated;
        }

        public async Task DeleteEntryAsync(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return;
            }

            bool removed;
            lock (_sync)
            {
                removed = _entriesById.Remove(id);
                _deletedIds.Add(id);
                if (removed)
                {
                    RebuildSortedLocked();
                }
            }

            if (removed)
            {
                HistoryChanged?.Invoke();
                await SaveNowAsync().ConfigureAwait(false);
            }
        }

        public async Task ClearAsync(string serverUrl, string topic)
        {
            lock (_sync)
            {
                _serverUrl = NormalizeServerUrl(serverUrl);
                _topic = NormalizeTopic(topic);
                _clearedBeforeUnixTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                _deletedIds.Clear();
                _entriesById.Clear();
                _sortedEntries = new List<HistoryEntry>();
            }

            HistoryChanged?.Invoke();
            await SaveNowAsync().ConfigureAwait(false);
        }

        public async Task ResetForConnectionAsync(string serverUrl, string topic)
        {
            lock (_sync)
            {
                _serverUrl = NormalizeServerUrl(serverUrl);
                _topic = NormalizeTopic(topic);
                _clearedBeforeUnixTime = null;
                _deletedIds.Clear();
                _entriesById.Clear();
                _sortedEntries = new List<HistoryEntry>();
            }

            HistoryChanged?.Invoke();
            await SaveNowAsync().ConfigureAwait(false);
        }

        public async Task UpdateConnectionKeepHistoryAsync(string serverUrl, string topic)
        {
            lock (_sync)
            {
                _serverUrl = NormalizeServerUrl(serverUrl);
                _topic = NormalizeTopic(topic);
                _clearedBeforeUnixTime = null;
            }

            HistoryChanged?.Invoke();
            await SaveNowAsync().ConfigureAwait(false);
        }

        public static async Task ExportAsync(string filePath, IReadOnlyList<HistoryEntry> entries)
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();

            switch (ext)
            {
                case ".json":
                {
                    await using FileStream fs = File.Create(filePath);
                    await JsonSerializer.SerializeAsync(fs, entries, JsonOptions).ConfigureAwait(false);
                    break;
                }
                case ".csv":
                {
                    var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
                    await using var writer = new StreamWriter(filePath, append: false, encoding: utf8Bom);
                    await writer.WriteLineAsync("Timestamp,UnixTime,Id,Title,Message").ConfigureAwait(false);
                    foreach (HistoryEntry entry in entries)
                    {
                        string localTime = FormatIsoLocal(entry.SentUnixTime);
                        string line = string.Join(
                            ",",
                            EscapeCsvField(localTime),
                            entry.SentUnixTime.ToString(CultureInfo.InvariantCulture),
                            EscapeCsvField(entry.Id),
                            EscapeCsvField(entry.Title ?? string.Empty),
                            EscapeCsvField(entry.Message));
                        await writer.WriteLineAsync(line).ConfigureAwait(false);
                    }
                    break;
                }
                default:
                {
                    await using var writer = new StreamWriter(filePath, append: false, encoding: Encoding.UTF8);
                    foreach (HistoryEntry entry in entries)
                    {
                        string localTime = FormatIsoLocal(entry.SentUnixTime);
                        string line = string.IsNullOrWhiteSpace(entry.Title)
                            ? $"[{localTime}] {entry.Message}"
                            : $"[{localTime}] {entry.Title} — {entry.Message}";
                        await writer.WriteLineAsync(line).ConfigureAwait(false);
                    }
                    break;
                }
            }
        }

        private static string FormatIsoLocal(long unixTime)
        {
            try
            {
                return DateTimeOffset.FromUnixTimeSeconds(unixTime).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string EscapeCsvField(string? value)
        {
            string text = value ?? string.Empty;

            // Neutralize spreadsheet formula-injection prefixes.
            if (text.Length > 0 && (text[0] == '=' || text[0] == '+' || text[0] == '-' || text[0] == '@' || text[0] == '\t' || text[0] == '\r'))
            {
                text = "'" + text;
            }

            if (text.Contains(',') || text.Contains('"') || text.Contains('\r') || text.Contains('\n'))
            {
                return "\"" + text.Replace("\"", "\"\"") + "\"";
            }

            return text;
        }

        private static HistoryEntry ToEntry(NtfyMessage message)
        {
            string text = message.Message ?? string.Empty;
            long sentTime = message.Time > 0 ? message.Time : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string id = !string.IsNullOrEmpty(message.Id) ? message.Id : $"{sentTime}:{text}";

            return new HistoryEntry
            {
                Id = id,
                SentUnixTime = sentTime,
                Title = string.IsNullOrWhiteSpace(message.Title) ? null : message.Title.Trim(),
                Message = text,
            };
        }

        private void RebuildSortedLocked()
        {
            _sortedEntries = _entriesById.Values
                .OrderByDescending(e => e.SentUnixTime)
                .ThenByDescending(e => e.Id, StringComparer.Ordinal)
                .ToList();
        }

        private bool MatchesConnectionLocked(string serverUrl, string topic)
        {
            return string.Equals(_serverUrl, NormalizeServerUrl(serverUrl), StringComparison.OrdinalIgnoreCase)
                && string.Equals(_topic, NormalizeTopic(topic), StringComparison.Ordinal);
        }

        private void ScheduleSave()
        {
            bool startLoop = false;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _savePending = true;
                if (!_saveLoopRunning)
                {
                    _saveLoopRunning = true;
                    startLoop = true;
                }
            }

            if (startLoop)
            {
                _ = Task.Run(RunCoalescedSaveLoopAsync);
            }
        }

        private async Task RunCoalescedSaveLoopAsync()
        {
            while (true)
            {
                HistoryStoreData? snapshot = null;
                lock (_sync)
                {
                    if (_disposed || !_savePending)
                    {
                        _saveLoopRunning = false;
                        return;
                    }

                    _savePending = false;
                    snapshot = CreateSnapshotLocked();
                }

                if (snapshot is not null)
                {
                    await WriteSnapshotAsync(snapshot).ConfigureAwait(false);
                }
            }
        }

        private async Task SaveNowAsync()
        {
            HistoryStoreData snapshot;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _savePending = false;
                snapshot = CreateSnapshotLocked();
            }

            await WriteSnapshotAsync(snapshot).ConfigureAwait(false);
        }

        private HistoryStoreData CreateSnapshotLocked()
        {
            return new HistoryStoreData
            {
                ServerUrl = _serverUrl,
                Topic = _topic,
                ClearedBeforeUnixTime = _clearedBeforeUnixTime,
                DeletedIds = new List<string>(_deletedIds),
                Entries = new List<HistoryEntry>(_sortedEntries),
            };
        }

        private async Task WriteSnapshotAsync(HistoryStoreData snapshot)
        {
            try
            {
                await _ioLock.WaitAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            try
            {
                if (_disposed)
                {
                    return;
                }

                Directory.CreateDirectory(_historyDir);
                string tempPath = Path.Combine(_historyDir, $"history.{Guid.NewGuid():N}.tmp");
                await using (FileStream fs = File.Create(tempPath))
                {
                    await JsonSerializer.SerializeAsync(fs, snapshot, JsonOptions).ConfigureAwait(false);
                }

                File.Move(tempPath, _historyPath, overwrite: true);
            }
            catch
            {
                // Best-effort persistence.
            }
            finally
            {
                try
                {
                    _ioLock.Release();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        private void BackupCorruptHistory()
        {
            try
            {
                if (File.Exists(_historyPath))
                {
                    string backupPath = Path.Combine(_historyDir, "history.json.bak");
                    File.Copy(_historyPath, backupPath, overwrite: true);
                }
            }
            catch
            {
            }
        }

        private static string NormalizeServerUrl(string? serverUrl) =>
            string.IsNullOrWhiteSpace(serverUrl) ? string.Empty : serverUrl.Trim().TrimEnd('/');

        private static string NormalizeTopic(string? topic) =>
            topic?.Trim() ?? string.Empty;

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _savePending = false;
            }

            _ioLock.Dispose();
        }
    }
}
