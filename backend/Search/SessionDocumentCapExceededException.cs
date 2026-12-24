namespace DocAI.Search;

/// <summary>Thrown when a session already has <see cref="SessionDocumentLimits.MaxDocumentsPerSession"/> documents.</summary>
public sealed class SessionDocumentCapExceededException(string sessionId) : Exception(ErrorMessage)
{
    public const string ErrorMessage = "This chat already has the maximum of 5 documents.";
    public string SessionId { get; } = sessionId;
}