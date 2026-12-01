using System.Collections.Generic;

namespace WiwiWidget.Models
{
    public sealed record HistoryEntry
    {
        public string Id { get; init; } = string.Empty;
        public long SentUnixTime { get; init; }
        public string? Title { get; init; }
        public string Message { get; init; } = string.Empty;
    }

    public sealed class HistoryStoreData
    {
        public string ServerUrl { get; set; } = string.Empty;
        public string Topic { get; set; } = string.Empty;
        public long? ClearedBeforeUnixTime { get; set; }
        public List<string> DeletedIds { get; set; } = new();
        public List<HistoryEntry> Entries { get; set; } = new();
    }
}
