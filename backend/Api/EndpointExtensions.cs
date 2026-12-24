namespace DocAI.Api;

internal static class EndpointExtensions
{
    internal static WebApplication MapDocAIApi(this WebApplication app)
    {
        LegacyDocumentEndpoints.Map(app);
        SessionEndpoints.Map(app);
        ReportEndpoints.Map(app);
        ChatEndpoints.Map(app);
        return app;
    }
}