using System.Text;
using System.Text.Json;
using DocAI.Rag;

namespace DocAI.Evals;

/// <summary>
/// Parses the /api/chat SSE stream (data: {...}\n\n events) into a transcript.
/// Unknown event shapes and malformed payloads are captured, never thrown.
/// </summary>
public static class SseParser
{
    sealed record ErrorPayload(string Message);

    public static ChatTranscript ParseChat(string body)
    {
        var traces = new List<TraceEvent>();
        var tokens = new StringBuilder();
        DoneEvent? done = null;
        var errors = new List<string>();

        foreach (var rawEvent in body.Replace("\r\n", "\n").Split(["\n\n"], StringSplitOptions.RemoveEmptyEntries))
        {
            var payload = rawEvent
                .Split('\n')
                .Where(line => line.StartsWith("data:", StringComparison.Ordinal))
                .Select(line => line["data:".Length..].Trim())
                .Where(text => text.Length > 0)
                .ToList();
            if (payload.Count == 0) continue;

            var json = string.Join("\n", payload);
            try
            {
                using var document = JsonDocument.Parse(json);
                var type = document.RootElement.TryGetProperty("type", out var typeElement)
                    ? typeElement.GetString()
                    : null;

                switch (type)
                {
                    case "trace" when document.RootElement.Deserialize<TraceEvent>(EvalDefaults.Json) is { } trace:
                        traces.Add(trace);
                        break;
                    case "token" when document.RootElement.Deserialize<TokenEvent>(EvalDefaults.Json) is { } token:
                        tokens.Append(token.Text);
                        break;
                    case "done" when document.RootElement.Deserialize<DoneEvent>(EvalDefaults.Json) is { } doneEvent:
                        done = doneEvent;
                        break;
                    case "error":
                        var message = document.RootElement.TryGetProperty("message", out var messageElement)
                            ? messageElement.GetString()
                            : "unknown error";
                        errors.Add(message ?? "unknown error");
                        break;
                }
            }
            catch (JsonException exception)
            {
                errors.Add($"unparseable SSE payload: {exception.Message}");
            }
        }

        return new ChatTranscript(traces, tokens.ToString(), done, errors);
    }
}
