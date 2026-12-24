using Microsoft.Extensions.Logging.Abstractions;
using DocAI.Contracts;
using DocAI.Documents;
using DocAI.Llm;
using DocAI.Memory;
using DocAI.Rag;
using DocAI.Search;
using Xunit;

namespace DocAI.UnitTests;

/// <summary>
/// T-04: RagPipeline event contract suite. Verifies the RunAsync IAsyncEnumerable contract:
/// event ordering (Trace -> N tokens -> Done), answer reconstruction, usage/timing on the
/// DoneEvent, trace sources matching the vector store, cancellation semantics, empty-reply
/// behavior, memory updates, and the streaming error path.
/// </summary>
public sealed class RagPipelineEventTests
{
    const string Question = "what is alpha?";
    const string SessionId = "session-1";

    /// <summary>
    /// The fake splits its Reply on spaces and streams each word with a trailing space,
    /// so the Reply must end in whitespace for token concatenation to round-trip exactly.
    /// </summary>
    const string Reply = "fake answer ";

    sealed class NoopCompactor : IConversationCompactor
    {
        public Task CompactAsync(ConversationSession session, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    static SearchMemoryVectorStore CreateVectorStore()
    {
        var store = new SearchMemoryVectorStore();
        store.Add(SessionId,
        [
            new Chunk("doc1", "Doc One", 0, "alpha chunk", [1f, 0f]),
            new Chunk("doc1", "Doc One", 1, "alpha beta chunk", [0.9f, 0.1f]),
        ]);
        store.Add(SessionId,
        [
            new Chunk("doc2", "Doc Two", 0, "unrelated chunk", [0f, 1f]),
        ]);
        return store;
    }

    static (
        RagPipeline Pipeline,
        FakeChatClient Chat,
        FakeEmbeddingClient Embeddings,
        SearchMemoryVectorStore Store,
        ConversationMemory Sessions)
    Build(string reply = Reply)
    {
        var chat = new FakeChatClient { Reply = reply };
        var embeddings = new FakeEmbeddingClient { DefaultVector = [1f, 0f] };
        var store = CreateVectorStore();
        var retriever = new DocumentRetriever(embeddings, store);
        var sessions = new ConversationMemory();
        var pipeline = new RagPipeline(
            retriever,
            new RagPromptBuilder(),
            sessions,
            new NoopCompactor(),
            chat,
            NullLogger<RagPipeline>.Instance);

        return (pipeline, chat, embeddings, store, sessions);
    }

    static async Task<List<RagEvent>> CollectAsync(RagPipeline pipeline, string sessionId = SessionId)
    {
        var events = new List<RagEvent>();
        await foreach (var ragEvent in pipeline.RunAsync(sessionId, Question))
            events.Add(ragEvent);
        return events;
    }

    [Fact]
    public async Task RunAsync_YieldsExactlyOneTraceFirstThenTokensThenExactlyOneDoneLast()
    {
        var (pipeline, chat, _, _, _) = Build();

        var events = await CollectAsync(pipeline);

        Assert.IsType<TraceEvent>(events[0]);
        Assert.IsType<DoneEvent>(events[^1]);
        Assert.Equal(1, events.Count(e => e is TraceEvent));
        Assert.Equal(1, events.Count(e => e is DoneEvent));
        var tokenCount = events.Count(e => e is TokenEvent);
        Assert.Equal(events.Count - 2, tokenCount);
        for (var i = 1; i < events.Count - 1; i++)
            Assert.IsType<TokenEvent>(events[i]);
        Assert.Equal(1, chat.StreamCallCount);
    }

    [Fact]
    public async Task RunAsync_TokenEventsConcatenateToReply()
    {
        var (pipeline, _, _, _, _) = Build(reply: "one two three four ");

        var events = await CollectAsync(pipeline);

        var answer = string.Concat(events.OfType<TokenEvent>().Select(token => token.Text));
        Assert.Equal("one two three four ", answer);
    }

    [Fact]
    public async Task RunAsync_DoneEventCarriesUsageAndTiming()
    {
        var (pipeline, chat, _, _, _) = Build();

        var events = await CollectAsync(pipeline);
        var done = Assert.IsType<DoneEvent>(events.Single(e => e is DoneEvent));

        Assert.Equal(10, done.PromptTokens);
        Assert.Equal(5, done.CompletionTokens);
        Assert.Equal(15, chat.StreamUsage!.TotalTokens);
        Assert.NotNull(done.TtftMs);
        Assert.True(done.TtftMs >= 0, $"TTFT was {done.TtftMs}, expected non-negative");
        Assert.True(done.TotalMs >= 0, $"Total was {done.TotalMs}, expected non-negative");
        Assert.True(done.TotalMs >= done.TtftMs, "total elapsed must be >= TTFT");
    }

    [Fact]
    public async Task RunAsync_TraceSourcesMatchVectorStoreSearchResults()
    {
        var (pipeline, _, embeddings, store, _) = Build();

        var expected = store.Search(embeddings.DefaultVector, documentIds: store.GetReadyDocumentIds(SessionId));
        var events = await CollectAsync(pipeline);
        var trace = Assert.IsType<TraceEvent>(events[0]);

        Assert.Equal(expected.Count, trace.Sources.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Chunk.DocName, trace.Sources[i].Doc);
            Assert.Equal(expected[i].Chunk.Text, trace.Sources[i].Text);
            Assert.Equal(Math.Round(expected[i].Score, 3), trace.Sources[i].Score);
        }
    }

    [Fact]
    public async Task RunAsync_CancelledMidStream_StopsWithoutDoneEventOrUnexpectedException()
    {
        var (pipeline, _, _, _, sessions) = Build();

        var cts = new CancellationTokenSource();
        var seen = new List<RagEvent>();
        var enumerator = pipeline.RunAsync(SessionId, Question, cts.Token).GetAsyncEnumerator(cts.Token);
        try
        {
            Assert.True(await enumerator.MoveNextAsync());
            seen.Add(enumerator.Current);
            Assert.True(await enumerator.MoveNextAsync());
            seen.Add(enumerator.Current);

            cts.Cancel();

            var stopped = false;
            try
            {
                stopped = !await enumerator.MoveNextAsync();
            }
            catch (Exception ex) when (ex is OperationCanceledException or AggregateException)
            {
                stopped = true;
            }

            Assert.True(stopped, "enumeration should stop (false or a cancellation exception) after the token is cancelled");
            Assert.IsType<TraceEvent>(seen[0]);
            Assert.IsType<TokenEvent>(seen[1]);
            Assert.DoesNotContain(seen, e => e is DoneEvent);
            Assert.Equal(0, sessions.Get(SessionId).TurnCount);
        }
        finally
        {
            await enumerator.DisposeAsync();
        }
    }

    [Fact]
    public async Task RunAsync_EmptyReply_EmitsTraceAndDoneWithZeroTokens()
    {
        var (pipeline, _, _, _, _) = Build(reply: "");

        var events = await CollectAsync(pipeline);
        var done = Assert.IsType<DoneEvent>(events[^1]);

        Assert.Equal(2, events.Count);
        Assert.IsType<TraceEvent>(events[0]);
        Assert.Equal(0, events.Count(e => e is TokenEvent));
        Assert.Null(done.TtftMs);
        Assert.True(done.TotalMs >= 0);
    }

    [Fact]
    public async Task RunAsync_AfterCompletion_SessionMemoryContainsQuestionAndAnswerTurns()
    {
        var (pipeline, _, _, _, sessions) = Build();

        var events = await CollectAsync(pipeline);
        var answer = string.Concat(events.OfType<TokenEvent>().Select(token => token.Text));

        var session = sessions.Get(SessionId);
        Assert.Equal(2, session.TurnCount);
        Assert.Equal("user", session.Turns[0].Role);
        Assert.Equal(Question, session.Turns[0].Content);
        Assert.Equal("assistant", session.Turns[1].Role);
        Assert.Equal(Reply, session.Turns[1].Content);
        Assert.Equal(answer, session.Turns[1].Content);
    }

    [Fact]
    public async Task RunAsync_StreamingError_PropagatesFromEnumerable()
    {
        var (pipeline, chat, _, _, sessions) = Build();
        chat.StreamError = new InvalidOperationException("stream boom");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in pipeline.RunAsync(SessionId, Question)) { }
        });

        Assert.Equal("stream boom", exception.Message);
        Assert.Equal(1, chat.StreamCallCount);
        Assert.Equal(0, sessions.Get(SessionId).TurnCount);
    }
}
