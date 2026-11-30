using brownstone_hub_api.Models;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace brownstone_hub_api.Services.AICopilotService;

public sealed record WrenSpeechSession(string Token, string Region);

public sealed class WrenSpeechSessionService(HttpClient client, IConfiguration configuration)
{
    public async Task<ServiceResponse<WrenSpeechSession>> StartAsync(CancellationToken cancellationToken)
    {
        var region = configuration["WrenVoice:Region"]?.Trim().ToLowerInvariant();
        var key = configuration["WrenVoice:Key"]?.Trim();
        if (string.IsNullOrWhiteSpace(key) || region == null || !Regex.IsMatch(region, @"\A[a-z0-9]{2,30}\z"))
            return ServiceResponse<WrenSpeechSession>.CreateError("Voice is currently unavailable. You can still type to Wren.",
                statusCode: StatusCodes.Status503ServiceUnavailable);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{region}.api.cognitive.microsoft.com/sts/v1.0/issueToken")
        {
            Content = new ByteArrayContent([])
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");
        request.Headers.Add("Ocp-Apim-Subscription-Key", key);
        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var speechToken = (await response.Content.ReadAsStringAsync(cancellationToken)).Trim();
                if (speechToken.Length > 0)
                    return ServiceResponse<WrenSpeechSession>.CreateSuccess(new(speechToken, region));
            }
        }
        catch (HttpRequestException)
        {
            // Return a generic error without forwarding upstream response or credential data.
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The provider request timed out.
        }

        return ServiceResponse<WrenSpeechSession>.CreateError("Could not connect to Wren voice. Please try again.",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}
