using System.Reflection;
using System.Text.Json;
using EdiFabric.Core.Model.Edi;
using EdiFabric.Core.Model.Edi.ErrorContexts;
using EdiFabric.Framework;
using EdiFabric.Framework.Readers;
using EdiFabric.Framework.Writers;

namespace EdiFabric.Api.DotNet
{
    /// <summary>VDA: /vda/read, /vda/write and /vda/validate. A message starts with the first record of its template, such as 511 for 4905.</summary>
    public sealed class VdaService : EdiService
    {
        public override string Standard => "vda";

        protected override async Task<object> ReadEdiAsync(Stream input, ReadParams parameters, CancellationToken token)
        {
            var result = new List<FlatMessage>();

            using var reader = new VdaReader(input, record =>
            {
                if (record.Length < 3)
                    return null;

                var type = EdiTemplates.FindVdaByRecord(record[..3], parameters.Model);
                if (type == null)
                    return null;

                var id = type.GetCustomAttribute<EdiFabric.Core.Annotations.Edi.MessageAttribute>()!.Id;
                return new MessageContext(id, null, null, null, "VDA", null, type.GetTypeInfo(), null, null, null, null);
            }, parameters.ToVdaReaderSettings());

            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                var message = new FlatMessage();
                result.Add(message);

                switch (reader.Item)
                {
                    case EdiMessage ediMessage:
                        // EdiNation names VDA messages after their first record, such as 511 for 4905.
                        message.Id = EdiTemplates.VdaRecordOf(ediMessage.GetType()) ?? ediMessage.Name;
                        message.Value = ToJson(ediMessage, parameters.IgnoreNullValues);
                        if (ediMessage.HasErrors)
                            message.Result.Details.AddRange(ediMessage.ErrorContext.ToDetails(OperationStatus.Error));
                        break;

                    case ReaderErrorContext error:
                        message.Result.Details.Add(error.ToDetail(OperationStatus.Error));
                        break;
                }
            }

            return result;
        }

        protected override async Task<byte[]> WriteEdiAsync(Stream json, WriteParams parameters, CancellationToken token)
        {
            var message = await EdiJson.DeserializeAsync<FlatMessage>(json, token).ConfigureAwait(false);

            using var output = new MemoryStream();
            using (var writer = new VdaWriter(output, parameters.Postfix, EdiEncoding.Get(parameters.CharSet)))
                await writer.WriteAsync(ToMessage(message), token).ConfigureAwait(false);

            return output.ToArray();
        }

        protected override async Task<OperationResult> ValidateEdiAsync(Stream json, ValidateParams parameters, CancellationToken token)
        {
            var message = await EdiJson.DeserializeAsync<FlatMessage>(json, token).ConfigureAwait(false);
            var result = new OperationResult();

            var validation = await ToMessage(message).IsValidAsync(token, parameters.ToVdaValidationSettings()).ConfigureAwait(false);
            validation.Item2.Index = 0;
            result.Details.AddRange(validation.Item2.ToDetails(OperationStatus.Error));
            result.LastIndex = validation.Item2.ValidatedSegmentsCount;

            return result;
        }

        // The template of the message: its Id, the first record such as 511 or the message such as 4905, or else its first record.
        private static EdiMessage ToMessage(FlatMessage message)
        {
            var json = message.Value.AsTransaction("message");
            var model = json.Model();

            Type? type = null;
            if (!string.IsNullOrEmpty(message.Id))
                type = EdiTemplates.FindVdaByRecord(message.Id, model) ?? EdiTemplates.Find("VDA", message.Id, null, model);
            else
            {
                var first = json.EnumerateObject().FirstOrDefault(p => p.Value.ValueKind == JsonValueKind.Object && p.Name != "Model");
                var record = ((JsonElement?)first.Value).Get("RecordType_01").Text();
                if (!string.IsNullOrEmpty(record))
                    type = EdiTemplates.FindVdaByRecord(record, model);
            }

            return json.ToMessage(type ?? throw new InvalidDataException("No VDA template was found: set Id to the message, such as 4905."));
        }
    }
}
