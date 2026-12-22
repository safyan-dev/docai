namespace RagLab.Data;

/// <summary>
/// Migration code is static and cannot reach app configuration, but the vector column
/// size follows <see cref="Configuration.LlmOptions.EmbeddingDimensions"/>. The host
/// publishes the configured value here before running migrations; anything else
/// (including tests applying migrations directly) falls back to the 768 production default.
/// </summary>
public static class MigrationEmbeddingDimensions
{
    public static int? Current { get; set; }

    public static int Resolve() => Current ?? 768;
}
