using System.Reflection;
using System.Text.Json;
using EdiFabric.Core.Model.Edi;
using EdiFabric.Core.Model.Edi.ErrorContexts;
using EdiFabric.Core.Model.Hl7;
using EdiFabric.Framework;
using EdiFabric.Framework.Readers;
using EdiFabric.Framework.Writers;

namespace EdiFabric.Api.DotNet
{
    /// <summary>HL7 version 2: /hl7/read, /hl7/write and /hl7/validate.</summary>
    public sealed class Hl7Service : EdiService
    {
        public override string Standard => "hl7";

        protected override async Task<object> ReadEdiAsync(Stream input, ReadParams parameters, CancellationToken token)
        {
            var result = new List<Hl7Interchange>();
            Hl7Interchange? interchange = null;
            Hl7Group? group = null;

            using var reader = new Hl7Reader(input,
                (FHS fhs, BHS bhs, MSH msh) => FindType(msh.MessageType_09?.MessageCode_01 + msh.MessageType_09?.TriggerEvent_02, msh.VersionID_12?.VersionID_01, parameters.Model).GetTypeInfo(),
                parameters.ToHl7ReaderSettings());

            Hl7Interchange Current()
            {
                if (interchange == null)
                {
                    interchange = new Hl7Interchange();
                    result.Add(interchange);
                }

                return interchange;
            }

            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                switch (reader.Item)
                {
                    case FHS fhs:
                        if (interchange != null)
                            interchange.Result.LastIndex = reader.CurrentSegmentIndex;

                        interchange = null;
                        group = null;
                        Current().FHS = fhs;
                        break;

                    case BHS bhs:
                        group = new Hl7Group { BHS = bhs };
                        (Current().Groups ??= new()).Add(group);
                        break;

                    case EdiMessage message:
                        if (group == null)
                        {
                            group = new Hl7Group();
                            (Current().Groups ??= new()).Add(group);
                        }

                        (group.Transactions ??= new()).Add(ToJson(message, parameters.IgnoreNullValues)!);
                        if (message.HasErrors)
                            Current().Result.Details.AddRange(message.ErrorContext.ToDetails(OperationStatus.Error));
                        break;

                    case BTS bts when group != null:
                        (group.BTSTrailers ??= new()).Add(bts);
                        break;

                    case FTS fts when interchange != null:
                        (interchange.FTSTrailers ??= new()).Add(fts);
                        break;

                    case ReaderErrorContext error:
                        Current().Result.Details.Add(error.ToDetail(OperationStatus.Error));
                        break;
                }
            }

            if (interchange != null)
                interchange.Result.LastIndex = reader.CurrentSegmentIndex;

            return result;
        }

        protected override async Task<byte[]> WriteEdiAsync(Stream json, WriteParams parameters, CancellationToken token)
        {
            var interchange = await EdiJson.DeserializeAsync<Hl7Interchange>(json, token).ConfigureAwait(false);

            using var output = new MemoryStream();
            using (var writer = new Hl7Writer(output, parameters.ToHl7WriterSettings()))
            {
                if (interchange.FHS != null)
                    await writer.WriteAsync(interchange.FHS, interchange.FHS.ToSeparators()).ConfigureAwait(false);

                if (interchange.Groups == null)
                    throw new InvalidDataException("No groups in HL7 batch.");

                foreach (var group in interchange.Groups)
                {
                    if (group == null)
                        throw new InvalidDataException("Invalid HL7 batch.");

                    if (group.BHS != null)
                        await writer.WriteAsync(group.BHS, group.BHS.ToSeparators()).ConfigureAwait(false);

                    if (group.Transactions == null)
                        throw new InvalidDataException("No transactions in batch.");

                    foreach (var transaction in group.Transactions)
                    {
                        var (message, separators) = ToMessage(transaction);
                        await writer.WriteAsync(message, token, true, separators).ConfigureAwait(false);
                    }
                }
            }

            return output.ToArray();
        }

        protected override async Task<OperationResult> ValidateEdiAsync(Stream json, ValidateParams parameters, CancellationToken token)
        {
            var interchange = await EdiJson.DeserializeAsync<Hl7Interchange>(json, token).ConfigureAwait(false);
            var settings = parameters.ToHl7ValidationSettings();
            var result = new OperationResult();
            var index = 0;

            if (interchange.FHS != null)
            {
                index++;
                foreach (var info in interchange.FHS.Validate(settings))
                    result.Details.AddRange(info.ToDetails(index, OperationStatus.Info));
            }

            foreach (var group in interchange.Groups ?? new())
            {
                if (group.BHS != null)
                {
                    index++;
                    foreach (var info in group.BHS.Validate(settings))
                        result.Details.AddRange(info.ToDetails(index, OperationStatus.Info));
                }

                foreach (var transaction in group.Transactions ?? new())
                {
                    var (message, _) = ToMessage(transaction);
                    var validation = await message.IsValidAsync(token, settings).ConfigureAwait(false);
                    validation.Item2.Index = index;
                    result.Details.AddRange(validation.Item2.ToDetails(OperationStatus.Error));
                    index += validation.Item2.ValidatedSegmentsCount;
                }

                foreach (var trailer in group.BTSTrailers ?? new())
                {
                    index++;
                    foreach (var info in trailer.Validate(settings))
                        result.Details.AddRange(info.ToDetails(index, OperationStatus.Info));
                }
            }

            foreach (var trailer in interchange.FTSTrailers ?? new())
            {
                index++;
                foreach (var info in trailer.Validate(settings))
                    result.Details.AddRange(info.ToDetails(index, OperationStatus.Info));
            }

            result.LastIndex = index;
            return result;
        }

        // The template of a message in the request, from MSH-9 and MSH-12, and its separators from MSH-1 and MSH-2.
        private static (EdiMessage Message, Separators Separators) ToMessage(object? transaction)
        {
            var json = transaction.AsTransaction("batch");
            var msh = ((JsonElement?)json).Get("MSH") ?? throw new InvalidDataException("MSH segment was not found.");
            var separators = EdiEnvelopes.ToHl7Separators(msh.Get("FieldSeparator_01").Text(), msh.Get("EncodingCharacters_02").Text());
            var messageType = msh.Get("MessageType_09");
            var type = FindType(messageType.Get("MessageCode_01").Text() + messageType.Get("TriggerEvent_02").Text(),
                msh.Get("VersionID_12").Get("VersionID_01").Text(), json.Model());

            return (json.ToMessage(type), separators);
        }

        // ediFabric .NET names HL7 versions by their first two parts: 2.6 is 26, 2.5.1 is 25.
        private static Type FindType(string? id, string? versionId, string? model)
        {
            string? version = null;
            if (!string.IsNullOrEmpty(versionId))
                version = string.Concat(versionId.Split('.').Take(2));

            return EdiTemplates.Find("HL7", id, version, model);
        }
    }
}
