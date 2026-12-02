using System.Reflection;
using System.Text.Json;
using EdiFabric.Core.Model.Edi;
using EdiFabric.Core.Model.Edi.ErrorContexts;
using EdiFabric.Core.Model.Telco;
using EdiFabric.Framework;
using EdiFabric.Framework.Readers;
using EdiFabric.Framework.Writers;

namespace EdiFabric.Api.DotNet
{
    /// <summary>NCPDP Telecommunication: /ncpdp/read, /ncpdp/write and /ncpdp/validate.</summary>
    public sealed class NcpdpService : EdiService
    {
        public override string Standard => "ncpdp";

        protected override async Task<object> ReadEdiAsync(Stream input, ReadParams parameters, CancellationToken token)
        {
            var transmission = new NcpdpTransmission();
            var result = new List<NcpdpTransmission> { transmission };

            // The reader picks the request or response header and the version, and asks for the assembly of the template.
            using var reader = new NcpdpTelcoReader(input,
                (Func<MessageContext, Assembly>)(context => EdiTemplates.Find("TELCO", context.Name, context.Version, parameters.Model).Assembly),
                EdiEncoding.Get(parameters.CharSet));

            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                switch (reader.Item)
                {
                    case TransmissionHeader header:
                        if (transmission.TransmissionHeader != null)
                        {
                            transmission.Result.LastIndex = reader.CurrentSegmentIndex;
                            transmission = new NcpdpTransmission();
                            result.Add(transmission);
                        }

                        transmission.TransmissionHeader = header;
                        break;

                    case EdiMessage message:
                        (transmission.Transactions ??= new()).Add(ToJson(message, parameters.IgnoreNullValues)!);
                        if (message.HasErrors)
                            transmission.Result.Details.AddRange(message.ErrorContext.ToDetails(OperationStatus.Error, true));
                        break;

                    case TransmissionTrailer trailer:
                        transmission.TransmissionTrailer = trailer;
                        break;

                    case ReaderErrorContext error:
                        transmission.Result.Details.Add(error.ToDetail(OperationStatus.Error));
                        break;
                }
            }

            transmission.Result.LastIndex = reader.CurrentSegmentIndex;
            return result;
        }

        protected override async Task<byte[]> WriteEdiAsync(Stream json, WriteParams parameters, CancellationToken token)
        {
            var transmission = await EdiJson.DeserializeAsync<NcpdpTransmission>(json, token).ConfigureAwait(false);

            using var output = new MemoryStream();
            using (var writer = new NcpdpTelcoWriter(output, parameters.NoG1, EdiEncoding.Get(parameters.CharSet)))
            {
                if (transmission.TransmissionHeader != null)
                    await writer.WriteAsync(transmission.TransmissionHeader, parameters.TrailerMessage).ConfigureAwait(false);

                if (transmission.Transactions == null)
                    throw new InvalidDataException("No transactions in batch.");

                foreach (var transaction in transmission.Transactions)
                    await writer.WriteAsync(ToMessage(transaction), token, true).ConfigureAwait(false);
            }

            return output.ToArray();
        }

        protected override async Task<OperationResult> ValidateEdiAsync(Stream json, ValidateParams parameters, CancellationToken token)
        {
            var transmission = await EdiJson.DeserializeAsync<NcpdpTransmission>(json, token).ConfigureAwait(false);
            var settings = parameters.ToNcpdpValidationSettings();
            var result = new OperationResult();
            var index = 0;

            if (transmission.TransmissionHeader != null)
            {
                index++;
                foreach (var info in transmission.TransmissionHeader.Validate(settings))
                    result.Details.AddRange(info.ToDetails(index, OperationStatus.Info, true));
            }

            foreach (var transaction in transmission.Transactions ?? new())
            {
                var message = ToMessage(transaction);
                var validation = await message.IsValidAsync(token, settings).ConfigureAwait(false);
                validation.Item2.Index = index;
                result.Details.AddRange(validation.Item2.ToDetails(OperationStatus.Error, true));
                index += validation.Item2.ValidatedSegmentsCount;
            }

            if (transmission.TransmissionTrailer != null)
            {
                index++;
                foreach (var info in transmission.TransmissionTrailer.Validate(settings))
                    result.Details.AddRange(info.ToDetails(index, OperationStatus.Info, true));
            }

            result.LastIndex = index;
            return result;
        }

        // The template of a transaction in the request, from its G1: a request has the transaction code, a response the status.
        private static EdiMessage ToMessage(object? transaction)
        {
            var json = transaction.AsTransaction("transmission");
            var g1 = ((JsonElement?)json).Get("G1") ?? throw new InvalidDataException("G1 segment was not found.");

            string? id;
            string? version;
            if (g1.Get("HeaderResponseStatus_5") != null)
            {
                id = "RESPONSE";
                version = g1.Get("VersionReleaseNumber_2").Text();
            }
            else
            {
                id = g1.Get("TransactionCode_4").Text();
                version = g1.Get("VersionReleaseNumber_3").Text();
            }

            var message = json.ToMessage(EdiTemplates.Find("TELCO", id, version, json.Model()));
            message.Version = version;
            return message;
        }
    }
}
