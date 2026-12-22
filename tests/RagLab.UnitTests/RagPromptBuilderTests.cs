using System.Text.Json;
using RagLab.Llm;
using RagLab.Memory;
using RagLab.Rag;
using RagLab.Search;
using Xunit;

namespace RagLab.UnitTests;

public class RagPromptBuilderTests
{
    static readonly RagPromptBuilder Builder = new();

    static RetrievalResult Result(string context) =>
        new(context, Array.Empty<RetrievedChunk>());

    static string Serialize(IEnumerable<ChatMessage> messages) =>
        JsonSerializer.Serialize(messages);

    [Fact]
    public void SystemPrompt_IsFirstMessage()
    {
        var session = new ConversationSession();
        session.AddTurn("user", "hi");

        var messages = Builder.Build(session, Result("ctx"), "question");

        Assert.Equal("system", messages[0].Role);
    }

    [Fact]
    public void SystemPrompt_IsByteIdentical_AcrossCallsWithDifferentInputs()
    {
        var sessionA = new ConversationSession();
        sessionA.AddTurn("user", "first question");
        sessionA.Summary = "Summary A";

        var sessionB = new ConversationSession();
        sessionB.AddTurn("user", "different question");
        sessionB.AddTurn("assistant", "different answer");

        var messagesA = Builder.Build(sessionA, Result("context A"), "question A");
        var messagesB = Builder.Build(sessionB, Result("context B"), "question B");

        Assert.Equal(Serialize(messagesA.Take(1)), Serialize(messagesB.Take(1)));
    }

    [Fact]
    public void SystemPrompt_ContainsCitationInstruction()
    {
        var messages = Builder.Build(new ConversationSession(), Result("ctx"), "q");

        Assert.Equal("system", messages[0].Role);
        Assert.Contains("Cite sources", messages[0].Content);
        Assert.Contains("[1], [2]", messages[0].Content);
    }

    [Fact]
    public void Summary_IsIncluded_OnlyWhenNonEmpty()
    {
        var withSummary = new ConversationSession { Summary = "We discussed vector search." };
        var withSummaryMessages = Builder.Build(withSummary, Result("ctx"), "q");

        Assert.Equal("system", withSummaryMessages[1].Role);
        Assert.Contains("We discussed vector search.", withSummaryMessages[1].Content);

        var withoutSummary = new ConversationSession();
        var withoutSummaryMessages = Builder.Build(withoutSummary, Result("ctx"), "q");

        Assert.DoesNotContain(withoutSummaryMessages, m => m.Content.Contains("Conversation summary so far"));
    }

    [Fact]
    public void HistoryTurns_AppearInChronologicalOrder_BetweenSystemPromptAndFinalUserMessage()
    {
        var session = new ConversationSession();
        session.AddTurn("user", "Turn A");
        session.AddTurn("assistant", "Turn B");
        session.AddTurn("user", "Turn C");

        var messages = Builder.Build(session, Result("ctx"), "final question");

        var systemIdx = 0;
        static int IndexOf(IReadOnlyList<ChatMessage> list, string content)
        {
            for (var i = 0; i < list.Count; i++)
                if (list[i].Content == content)
                    return i;
            return -1;
        }

        var aIdx = IndexOf(messages, "Turn A");
        var bIdx = IndexOf(messages, "Turn B");
        var cIdx = IndexOf(messages, "Turn C");
        var finalIdx = messages.Count - 1;

        Assert.Equal("user", messages[finalIdx].Role);
        Assert.True(systemIdx < aIdx);
        Assert.True(aIdx < bIdx);
        Assert.True(bIdx < cIdx);
        Assert.True(cIdx < finalIdx);
    }

    [Fact]
    public void FinalUserMessage_ContainsContext_ThenQuestion()
    {
        var context = "Some retrieved context text.";
        var messages = Builder.Build(new ConversationSession(), Result(context), "what about X?");

        var final = messages[^1];
        Assert.Equal("user", final.Role);
        Assert.Contains(context, final.Content);
        Assert.EndsWith("Question: what about X?", final.Content);
        Assert.True(final.Content.IndexOf(context) < final.Content.IndexOf("what about X?"));
    }

    [Fact]
    public void FinalUserMessage_PreservesNumberedSourceReferences_InRetrievalOrder()
    {
        var context = "[1] (a.pdf)\ntext of chunk one\n\n[2] (b.pdf)\ntext of chunk two";
        var messages = Builder.Build(new ConversationSession(), Result(context), "q");

        var final = messages[^1];
        var firstIdx = final.Content.IndexOf("[1] (a.pdf)");
        var secondIdx = final.Content.IndexOf("[2] (b.pdf)");

        Assert.True(firstIdx >= 0);
        Assert.True(secondIdx > firstIdx);
        Assert.Contains(context, final.Content);
    }

    [Fact]
    public void EmptyHistory_AndNoSummary_PromptIsExactlySystemPlusOneUserMessage()
    {
        var context = "retrieved context";
        var messages = Builder.Build(new ConversationSession(), Result(context), "the question");

        Assert.Equal(2, messages.Count);
        Assert.Equal("system", messages[0].Role);
        Assert.Equal("user", messages[1].Role);
        Assert.Equal($"Context:\n{context}\n\nQuestion: the question", messages[1].Content);
    }

    [Fact]
    public void Build_DoesNotMutateSession_AndIsDeterministic()
    {
        var session = new ConversationSession();
        session.AddTurn("user", "Turn A");
        session.AddTurn("assistant", "Turn B");
        var turnCountBefore = session.TurnCount;
        var turnsBefore = Serialize(session.Turns);

        var first = Builder.Build(session, Result("ctx"), "q");
        var second = Builder.Build(session, Result("ctx"), "q");

        Assert.Equal(Serialize(first), Serialize(second));
        Assert.Equal(turnCountBefore, session.TurnCount);
        Assert.Equal(turnsBefore, Serialize(session.Turns));
    }
}
