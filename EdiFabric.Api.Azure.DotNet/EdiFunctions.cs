using EdiFabric.Api.DotNet;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

/// <summary>
/// One function for every operation of EdiNation InHouse: POST /api/{standard}/{operation}, where standard is x12, edifact,
/// hl7, ncpdp or vda, and operation is read, write, validate or ack (x12 and edifact). The query parameters and the JSON are
/// the same as EdiNation's, so a client only changes the URL.
/// </summary>
public class EdiFunctions
{
    [Function("edi")]
    public async Task<HttpResponseData> Run(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "{standard}/{operation}")] HttpRequestData req,
        string standard, string operation, FunctionContext executionContext)
    {
        var logger = executionContext.GetLogger<EdiFunctions>();

        // The body is buffered first: ediFabric .NET reads it in its own way, and ASP.NET Core allows only async reads.
        using var body = new MemoryStream();
        await req.Body.CopyToAsync(body, executionContext.CancellationToken);
        body.Position = 0;

        var query = req.Query.AllKeys
            .Where(key => key != null)
            .Select(key => new KeyValuePair<string, string?>(key!, req.Query[key]));

        var response = await EdiServices.RunAsync(standard, operation, body, query, executionContext.CancellationToken);
        if (response.StatusCode >= 400)
            logger.LogError("{Standard}/{Operation}: {Status} {Body}", standard, operation, response.StatusCode, System.Text.Encoding.UTF8.GetString(response.Body));

        var res = req.CreateResponse((System.Net.HttpStatusCode)response.StatusCode);
        res.Headers.Add("Content-Type", response.ContentType);
        await res.Body.WriteAsync(response.Body, executionContext.CancellationToken);
        return res;
    }
}
