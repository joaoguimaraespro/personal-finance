using System.Net;
using System.Text;

namespace Integration.Tests.Infrastructure;

/// <summary>Stands in for Enable Banking: no test ever reaches the real provider. It lists no banks.</summary>
public sealed class FakeEnableBanking : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var response = request.Method == HttpMethod.Get && request.RequestUri?.AbsolutePath == "/aspsps"
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"aspsps\":[]}", Encoding.UTF8, "application/json"),
            }
            : new HttpResponseMessage(HttpStatusCode.NotFound);
        return Task.FromResult(response);
    }
}
