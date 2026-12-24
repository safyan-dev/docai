using DocAI.Rag;

namespace DocAI.UnitTests;

public sealed class RulesIntentClassifierTests
{
    readonly RulesIntentClassifier classifier = new();

    [Theory]
    [InlineData("Compare the refund terms across these documents")]
    [InlineData("Write a report synthesizing Q1 and Q2")]
    [InlineData("Analyze differences between vendor A and B")]
    public void Classify_report_phrases_return_report(string message) =>
        Assert.Equal(ChatIntent.Report, classifier.Classify(message));

    [Theory]
    [InlineData("What is the refund window?")]
    [InlineData("Who signed first?")]
    public void Classify_factual_questions_return_quick_ask(string message) =>
        Assert.Equal(ChatIntent.QuickAsk, classifier.Classify(message));

    [Fact]
    public void Classify_ambiguous_defaults_to_quick_ask() =>
        Assert.Equal(ChatIntent.QuickAsk, classifier.Classify("Tell me about the uploads"));
}