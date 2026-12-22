using System;
using System.Collections.Generic;
using System.Linq;
using RagLab.Documents;
using Xunit;

namespace RagLab.UnitTests;

public class TokenChunkerTests
{
    // 201 words per paragraph => ~1205 chars, so the "\n\n" separating paragraphs
    // (first '\n' at paragraph length) sits inside the chunker's backward search
    // window [minChars, targetChars] = [1200, 1600] for the first chunk.
    const int WordsPerParagraph = 201;
    const int MinTokens = 300;
    const int MaxTokens = 500;

    static string Word(int index) => $"w{index:D4}";

    // Paragraphs of unique 5-char words (~1205 chars each + "\n\n"). Words encode
    // their global index so every assertion can map chunk content back to exact
    // positions in the original text without ambiguity.
    static string BuildParagraphText(int paragraphCount)
    {
        var paragraphs = new List<string>(paragraphCount);
        for (var p = 0; p < paragraphCount; p++)
        {
            var words = new string[WordsPerParagraph];
            for (var w = 0; w < WordsPerParagraph; w++)
                words[w] = Word(p * WordsPerParagraph + w);
            paragraphs.Add(string.Join(" ", words));
        }
        return string.Join("\n\n", paragraphs);
    }

    static string[] WordsOf(string text) =>
        text.Split((char[])null!, StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void Split_ChunkSizesStayWithinTokenBudget_ForTextLargerThanMax()
    {
        var text = BuildParagraphText(4);

        var chunks = new TokenChunker().Split(text);

        Assert.True(chunks.Count >= 3, $"expected multiple chunks, got {chunks.Count}");
        foreach (var chunk in chunks)
        {
            var tokenEstimate = chunk.Length / 4;
            Assert.InRange(tokenEstimate, MinTokens, MaxTokens);
        }
    }

    [Fact]
    public void Split_ConsecutiveChunksShareOverlapContent_WhenOverlapTokensPositive()
    {
        var chunks = new TokenChunker().Split(BuildParagraphText(4));

        Assert.True(chunks.Count >= 2, $"expected multiple chunks, got {chunks.Count}");
        for (var i = 0; i < chunks.Count - 1; i++)
        {
            var shared = LargestSharedWordRun(chunks[i], chunks[i + 1]);
            Assert.True(shared >= 1, $"chunks {i} and {i + 1} share no overlapping content");
        }
    }

    [Fact]
    public void Split_ShortText_ProducesSingleChunkContainingTheText()
    {
        var chunks = new TokenChunker().Split("Hello, world!");

        var chunk = Assert.Single(chunks);
        Assert.Equal("Hello, world!", chunk);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" \t \r\n ")]
    public void Split_EmptyOrWhitespaceOnlyText_ReturnsEmptyChunkList(string text)
    {
        var chunks = new TokenChunker().Split(text);

        Assert.Empty(chunks);
    }

    [Fact]
    public void Split_LongWhitespaceOnlyText_ReturnsEmptyChunkListWithoutThrowing()
    {
        var chunks = new TokenChunker().Split(new string(' ', 5000));

        Assert.Empty(chunks);
    }

    [Fact]
    public void Split_LosesNoContent_AllWordsAppearExactlyOnceInOrder()
    {
        var text = BuildParagraphText(4);
        var originalWords = WordsOf(text);
        var chunks = new TokenChunker().Split(text);

        Assert.True(chunks.Count >= 2, $"expected multiple chunks, got {chunks.Count}");

        var previousStart = -1;
        var previousEnd = -1;
        var lastCoveredIndex = -1;
        for (var i = 0; i < chunks.Count; i++)
        {
            var chunkWords = WordsOf(chunks[i]);
            Assert.NotEmpty(chunkWords);

            var start = Array.IndexOf(originalWords, chunkWords[0], previousStart + 1);
            Assert.True(start >= 0, $"chunk {i} does not align with the original text");
            if (previousEnd >= 0)
                Assert.True(start <= previousEnd, $"chunk {i} starts after chunk {i - 1} ends — content gap");

            for (var j = 0; j < chunkWords.Length; j++)
                Assert.True(start + j < originalWords.Length &&
                            originalWords[start + j] == chunkWords[j],
                            $"chunk {i} diverges from the original text at word {start + j}");

            lastCoveredIndex = start + chunkWords.Length - 1;
            previousStart = start;
            previousEnd = lastCoveredIndex;
        }

        Assert.Equal(originalWords.Length - 1, lastCoveredIndex);
    }

    [Fact]
    public void Split_UnbrokenLongInput_ProducesChunksWithoutThrowingOrLosingContent()
    {
        var text = new string('a', 5000);

        var chunks = new TokenChunker().Split(text);

        Assert.True(chunks.Count >= 2, $"expected multiple chunks, got {chunks.Count}");
        Assert.All(chunks, chunk => Assert.False(string.IsNullOrWhiteSpace(chunk)));
        Assert.Equal(text, string.Concat(chunks));
    }

    [Fact]
    public void Split_CrlfAndLfLineEndings_ProduceTheSameChunks()
    {
        var lf = BuildParagraphText(4);
        var crlf = lf.Replace("\n", "\r\n");

        var lfChunks = new TokenChunker().Split(lf);
        var crlfChunks = new TokenChunker().Split(crlf);

        Assert.Equal(lfChunks.Count, crlfChunks.Count);
        Assert.Equal(lfChunks, crlfChunks);
    }

    [Theory]
    [InlineData(0, 500, 50)]
    [InlineData(-5, 500, 50)]
    [InlineData(500, 300, 50)]
    [InlineData(300, 500, -1)]
    public void Split_InvalidArguments_ThrowArgumentException(
        int minTokens, int maxTokens, int overlapTokens)
    {
        var exception = Assert.ThrowsAny<ArgumentException>(
            () => new TokenChunker().Split(BuildParagraphText(1), minTokens, maxTokens, overlapTokens));

        Assert.IsType<ArgumentOutOfRangeException>(exception);
    }

    [Fact]
    public void Split_PrefersParagraphBoundaries_OverMidSentenceCuts()
    {
        var chunks = new TokenChunker().Split(BuildParagraphText(4));

        Assert.True(chunks.Count >= 2, $"expected multiple chunks, got {chunks.Count}");
        for (var i = 0; i < chunks.Count - 1; i++)
        {
            var words = WordsOf(chunks[i]);
            var lastWordIndex = int.Parse(words[^1].Substring(1));
            Assert.True((lastWordIndex + 1) % WordsPerParagraph == 0,
                $"chunk {i} ends at word {lastWordIndex}, which is not a paragraph boundary");
        }
    }

    static int LargestSharedWordRun(string previous, string next)
    {
        var previousWords = WordsOf(previous);
        var nextWords = WordsOf(next);
        var maxLength = Math.Min(previousWords.Length, nextWords.Length);

        for (var k = maxLength; k >= 1; k--)
        {
            var matches = true;
            for (var j = 0; j < k; j++)
            {
                if (previousWords[previousWords.Length - k + j] != nextWords[j])
                {
                    matches = false;
                    break;
                }
            }
            if (matches) return k;
        }
        return 0;
    }
}
