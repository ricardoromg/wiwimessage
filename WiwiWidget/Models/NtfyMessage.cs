using System.Text.Json.Serialization;

namespace WiwiWidget.Models
{
    public sealed record NtfyMessage
    {
        [JsonPropertyName("id")]
        public string? Id { get; init; }

        [JsonPropertyName("time")]
        public long Time { get; init; }

        [JsonPropertyName("event")]
        public string? Event { get; init; }

        [JsonPropertyName("topic")]
        public string? Topic { get; init; }

        [JsonPropertyName("title")]
        public string? Title { get; init; }

        [JsonPropertyName("message")]
        public string? Message { get; init; }

        public string EffectiveEvent => string.IsNullOrWhiteSpace(Event) ? "message" : Event;
    }
}
