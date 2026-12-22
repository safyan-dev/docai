using System.Text.Json;

namespace RagLab.Tools;

public enum ArgLookup
{
    Missing,
    Invalid,
    Ok,
}

/// <summary>
/// Non-throwing JSON argument access: distinguishes absent (ok for optional
/// arguments) from present-but-wrong-type (always an invalid-arguments error).
/// </summary>
public static class ToolArgs
{
    public static ArgLookup GetString(JsonElement args, string name, out string? value)
    {
        value = null;
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var property))
            return ArgLookup.Missing;
        if (property.ValueKind != JsonValueKind.String)
            return ArgLookup.Invalid;

        value = property.GetString();
        return value is null ? ArgLookup.Invalid : ArgLookup.Ok;
    }

    public static ArgLookup GetInt(JsonElement args, string name, out int value)
    {
        value = default;
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var property))
            return ArgLookup.Missing;
        if (property.ValueKind is not JsonValueKind.Number || !property.TryGetInt32(out value))
            return ArgLookup.Invalid;

        return ArgLookup.Ok;
    }

    public static ArgLookup GetStringArray(JsonElement args, string name, out IReadOnlyList<string>? value)
    {
        value = null;
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var property))
            return ArgLookup.Missing;
        if (property.ValueKind != JsonValueKind.Array)
            return ArgLookup.Invalid;

        var items = new List<string>(property.GetArrayLength());
        foreach (var item in property.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } text)
                return ArgLookup.Invalid;
            items.Add(text);
        }

        value = items;
        return ArgLookup.Ok;
    }
}
