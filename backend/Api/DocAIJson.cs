using System.Text.Json;

namespace DocAI.Api;

internal static class DocAIJson
{
    internal static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
}