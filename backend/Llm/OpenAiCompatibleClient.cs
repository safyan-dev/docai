using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using RagLab.Configuration;

namespace RagLab.Llm;

public abstract class OpenAiCompatibleClient(HttpClient http, IOptions<LlmOptions> options)
{
    protected static readonly JsonSerializerOptions RequestJsonOptions =
        new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    protected LlmOptions Options => options.Value;

    protected async Task<HttpResponseMessage> PostAsync(
        string path,
        object body,
        HttpCompletionOption completion,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Options.BaseUrl.TrimEnd('/')}/{path}")
        {
            Content = new StringContent(JsonSerializer.Serialize(body, RequestJsonOptions), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Options.ApiKey);

        var response = await http.SendAsync(request, completion, cancellationToken);
        response.EnsureSuccessStatusCode();
        return response;
    }
}
