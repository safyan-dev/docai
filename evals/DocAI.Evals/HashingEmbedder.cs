using System.Text.RegularExpressions;

namespace DocAI.Evals;

/// <summary>
/// Deterministic lexical embedder used by the OFFLINE lane only. Tokens are hashed into a
/// fixed 256-dimensional signed bag-of-words vector (FNV-1a buckets, L2-normalized) so
/// lexical overlap drives retrieval — no network, no model, fully reproducible.
/// <see cref="LexicalEmbedder"/> adds TF-IDF weighting on top. This is a stand-in for real
/// embeddings, not a quality claim: live mode uses the real Gemini embedding model.
/// </summary>
public static partial class HashingEmbedder
{
    public const int Dimensions = 256;

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex TokenSeparatorRegex();

    static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "an", "the", "is", "are", "was", "were", "be", "been", "to", "of", "in", "on",
        "for", "and", "or", "it", "its", "do", "does", "did", "can", "could", "i", "you",
        "we", "my", "your", "our", "with", "what", "how", "when", "where", "which", "who",
        "why", "that", "this", "there", "at", "by", "from", "as", "if", "not", "no",
    };

    public static string[] Tokenize(string text) =>
        TokenSeparatorRegex()
            .Split(text.ToLowerInvariant())
            .Where(token => token.Length > 0)
            .ToArray();

    public static string[] SignificantTokens(string text)
    {
        var tokens = Tokenize(text);
        var filtered = tokens.Where(token => !StopWords.Contains(token)).ToArray();
        return filtered.Length > 0 ? filtered : tokens;
    }

    public static float[] Embed(string text) => Embed(text, _ => 1.0);

    /// <summary>Signed hashed bag-of-words with a per-token weight (e.g. TF-IDF), L2-normalized.</summary>
    public static float[] Embed(string text, Func<string, double> tokenWeight)
    {
        var vector = new float[Dimensions];
        foreach (var token in SignificantTokens(text))
        {
            var hash = Fnv1a(token);
            var dimension = (int)(hash % Dimensions);
            var sign = (hash & (1UL << 63)) == 0 ? 1f : -1f;
            vector[dimension] += sign * (float)tokenWeight(token);
        }

        var norm = MathF.Sqrt(vector.Sum(value => value * value));
        if (norm == 0f)
        {
            vector[0] = 1f;
            return vector;
        }

        for (var i = 0; i < Dimensions; i++) vector[i] /= norm;
        return vector;
    }

    static ulong Fnv1a(string value)
    {
        const ulong prime = 1099511628211UL;
        const ulong offset = 14695981039346656037UL;
        var hash = offset;
        foreach (var character in value)
        {
            hash ^= character;
            hash *= prime;
        }

        return hash;
    }
}

/// <summary>
/// TF-IDF weighted variant of the hashing embedder. Inverse document frequency is computed
/// over the golden document's chunk corpus (smoothed), so distinctive tokens like "429" or
/// "$12" dominate the cosine ranking — the classic vector-space retrieval model.
/// </summary>
public sealed class LexicalEmbedder
{
    readonly Dictionary<string, int> documentFrequency = new(StringComparer.Ordinal);
    readonly double corpusSize;

    /// <param name="corpus">The document's chunk texts — defines the IDF statistics.</param>
    public LexicalEmbedder(IEnumerable<string> corpus)
    {
        var documents = 0;
        foreach (var text in corpus)
        {
            documents++;
            foreach (var token in HashingEmbedder.SignificantTokens(text).Distinct())
                documentFrequency[token] = documentFrequency.GetValueOrDefault(token) + 1;
        }

        corpusSize = Math.Max(documents, 1);
    }

    public float[] Embed(string text) =>
        HashingEmbedder.Embed(text, token =>
            Math.Log((corpusSize + 1) / (documentFrequency.GetValueOrDefault(token) + 0.5)) + 1.0);
}
