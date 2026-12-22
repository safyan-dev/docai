using System.Text.Json;

namespace RagLab.Monitoring;

/// <summary>
/// A single monitoring event for a run, mirroring the RagEvent discriminator style.
/// Sequence is strictly monotonic per run, starting at 1; the snapshot marker uses 0.
/// </summary>
public sealed record EventEnvelope(string RunId, long Sequence, string Type, JsonElement Payload, DateTimeOffset TimestampUtc);
