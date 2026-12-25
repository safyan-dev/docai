namespace DocAI.Configuration;

public sealed class LlmOptions
{
    public const string SectionName = "Llm";

    public string BaseUrl { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public string ChatModel { get; set; } = "";
    public double Temperature { get; set; } = 0.2;
    public string EmbeddingModel { get; set; } = "";
    public int EmbeddingDimensions { get; set; } = 768;

    /// <summary>When true, register in-process LLM fakes instead of HTTP clients (local E2E host only).</summary>
    public bool UseTestFakes { get; set; }

    /// <summary>E2E only: pause before report writer completes so UI can capture in-progress stage.</summary>
    public int TestFakeReportWriterPauseMs { get; set; }
}
