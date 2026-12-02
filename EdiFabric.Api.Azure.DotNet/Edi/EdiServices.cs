namespace EdiFabric.Api.DotNet
{
    /// <summary>The services of the API, one per standard, and what the hosts need to start them and to answer errors.</summary>
    public static class EdiServices
    {
        public static readonly X12Service X12 = new();
        public static readonly EdifactService Edifact = new();
        public static readonly Hl7Service Hl7 = new();
        public static readonly NcpdpService Ncpdp = new();
        public static readonly VdaService Vda = new();

        public static IReadOnlyList<EdiService> All { get; } = new EdiService[] { X12, Edifact, Hl7, Ncpdp, Vda };

        /// <summary>The service of a standard, such as x12, or null.</summary>
        public static EdiService? For(string? standard) =>
            All.FirstOrDefault(s => string.Equals(s.Standard, standard, StringComparison.OrdinalIgnoreCase));

        /// <summary>Loads the templates and licenses ediFabric .NET. Call it once, when the host starts.</summary>
        /// <param name="serial">Your serial key.</param>
        /// <param name="templatesFolder">The folder of your template class libraries, or null for the template packages only.</param>
        public static void Init(string serial, string? templatesFolder)
        {
            EdiTemplates.Init(templatesFolder);
            Console.WriteLine($"EDI templates: {string.Join(", ", EdiTemplates.Assemblies)}");
            EdiLicense.Init(serial);
        }

        /// <summary>
        /// Runs POST /{standard}/{operation} for hosts without controllers, such as AWS Lambda and Azure Functions.
        /// Errors are answered as {"Code": 400, "Details": ["..."]}, like EdiNation.
        /// </summary>
        public static async Task<EdiResponse> RunAsync(string? standard, string? operation, Stream body,
            IEnumerable<KeyValuePair<string, string?>>? query, CancellationToken token = default)
        {
            var service = For(standard);
            operation = operation?.ToLowerInvariant();
            if (service == null || operation is not ("read" or "write" or "validate" or "ack") || (operation == "ack" && !service.HasAck))
                return EdiResponse.Error(404, $"There is no operation {standard}/{operation}.");

            try
            {
                if (body.CanSeek && body.Length == 0)
                    return EdiResponse.Error(400, "No data in request body.");

                switch (operation)
                {
                    case "read":
                        return EdiResponse.Json(await service.ReadAsync(body, EdiQuery.Bind<ReadParams>(query), token).ConfigureAwait(false));
                    case "write":
                        var writeParams = EdiQuery.Bind<WriteParams>(query);
                        return new EdiResponse(200, await service.WriteAsync(body, writeParams, token).ConfigureAwait(false), writeParams.ToContentType());
                    case "validate":
                        return EdiResponse.Json(await service.ValidateAsync(body, EdiQuery.Bind<ValidateParams>(query), token).ConfigureAwait(false));
                    default:
                        return EdiResponse.Json(await service.AckAsync(body, EdiQuery.Bind<AckParams>(query), token).ConfigureAwait(false));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.ToString());
                return EdiResponse.Error(StatusCodeFor(ex), ex.Message);
            }
        }

        /// <summary>
        /// The HTTP status for an exception, as EdiNation and ediFabric Cloud answer: 400 for the request, 401 for the serial,
        /// 403 for the plan, 503 when the license server can't be reached, 500 for anything else.
        /// </summary>
        public static int StatusCodeFor(Exception ex) => ex switch
        {
            InvalidDataException or NotSupportedException or System.Text.DecoderFallbackException => 400,
            LicenseException license => license.ErrorCode switch
            {
                620 or 628 or 629 or 631 or 632 or 635 => 401,
                630 or 633 or 634 or 638 or 639 => 403,
                640 => 503,
                _ => 500,
            },
            _ => 500,
        };
    }

    /// <summary>An answer of the API: the status, the body and its Content-Type.</summary>
    public sealed record EdiResponse(int StatusCode, byte[] Body, string ContentType)
    {
        public static EdiResponse Json(string json) => new(200, System.Text.Encoding.UTF8.GetBytes(json), "application/json; charset=utf-8");

        public static EdiResponse Error(int statusCode, string message) => new(statusCode,
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { Code = statusCode, Details = new[] { message } }),
            "application/json; charset=utf-8");
    }
}
