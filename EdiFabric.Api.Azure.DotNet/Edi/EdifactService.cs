using System.Reflection;
using System.Text.Json;
using EdiFabric.Core.Model.Edi;
using EdiFabric.Core.Model.Edi.Edifact;
using EdiFabric.Core.Model.Edi.ErrorContexts;
using EdiFabric.Framework;
using EdiFabric.Framework.Readers;
using EdiFabric.Framework.Writers;
using EdifactAckMan = EdiFabric.Plugins.Acknowledgments.Edifact.AckMan;
using EdifactAckSettings = EdiFabric.Plugins.Acknowledgments.Edifact.Model.AckSettings;

namespace EdiFabric.Api.DotNet
{
    /// <summary>EDIFACT, EANCOM, EDIGAS and IATA: /edifact/read, /edifact/write, /edifact/validate and /edifact/ack.</summary>
    public sealed class EdifactService : EdiService
    {
        public override string Standard => "edifact";
        public override bool HasAck => true;

        protected override async Task<object> ReadEdiAsync(Stream input, ReadParams parameters, CancellationToken token)
        {
            var result = new List<EdifactInterchange>();
            EdifactInterchange? interchange = null;
            EdifactGroup? group = null;

            using var reader = new EdifactReader(input,
                (UNB unb, UNG ung, UNH unh) => FindType(unh, ung, parameters.Model, parameters.EancomS3).GetTypeInfo(),
                parameters.ToEdifactReaderSettings());

            EdifactInterchange Current()
            {
                if (interchange == null)
                {
                    interchange = new EdifactInterchange();
                    result.Add(interchange);
                }

                return interchange;
            }

            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                switch (reader.Item)
                {
                    case UNB unb:
                        if (interchange != null)
                            interchange.Result.LastIndex = reader.CurrentSegmentIndex;

                        interchange = null;
                        group = null;
                        Current().UNB = unb;
                        if (reader.Separators.IsDifferent(Separators.Edifact))
                            interchange!.UNA = reader.Separators.ToUna();
                        break;

                    case UNG ung:
                        group = new EdifactGroup { UNG = ung };
                        (Current().Groups ??= new()).Add(group);
                        break;

                    case EdiMessage message:
                        if (group == null)
                        {
                            group = new EdifactGroup();
                            (Current().Groups ??= new()).Add(group);
                        }

                        (group.Transactions ??= new()).Add(ToJson(message, parameters.IgnoreNullValues)!);
                        if (message.HasErrors)
                            Current().Result.Details.AddRange(message.ErrorContext.ToDetails(OperationStatus.Error));
                        break;

                    case UNE une when group != null:
                        (group.UNETrailers ??= new()).Add(une);
                        break;

                    case UNZ unz when interchange != null:
                        (interchange.UNZTrailers ??= new()).Add(unz);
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
            var interchange = await EdiJson.DeserializeAsync<EdifactInterchange>(json, token).ConfigureAwait(false);
            if (interchange.UNB == null)
                throw new InvalidDataException("Invalid UNB.");

            using var output = new MemoryStream();
            using (var writer = new EdifactWriter(output, parameters.ToEdifactWriterSettings(interchange)))
            {
                await writer.WriteAsync(interchange.UNB).ConfigureAwait(false);

                if (interchange.Groups == null)
                    throw new InvalidDataException($"No items in interchange {interchange.UNB.InterchangeControlReference_5}.");

                foreach (var group in interchange.Groups)
                {
                    if (group == null)
                        throw new InvalidDataException($"Invalid content in interchange {interchange.UNB.InterchangeControlReference_5}.");

                    if (group.UNG != null)
                        await writer.WriteAsync(group.UNG).ConfigureAwait(false);

                    if (group.Transactions == null)
                        throw new InvalidDataException($"No transactions in interchange {interchange.UNB.InterchangeControlReference_5}.");

                    foreach (var transaction in group.Transactions)
                        await writer.WriteAsync(ToMessage(transaction, group.UNG, parameters.EancomS3), token).ConfigureAwait(false);
                }
            }

            return output.ToArray();
        }

        protected override async Task<OperationResult> ValidateEdiAsync(Stream json, ValidateParams parameters, CancellationToken token)
        {
            var interchange = await EdiJson.DeserializeAsync<EdifactInterchange>(json, token).ConfigureAwait(false);
            var result = new OperationResult();
            var groupIndexes = new Dictionary<string, int>();

            var settings = new EdifactAckSettings
            {
                AckHandler = (s, a) =>
                {
                    if (a.Message is TSCONTRL contrl)
                    {
                        result.Details.AddRange(contrl.ToDetails(a.InterchangeHeaderIndex - 1, groupIndexes, OperationStatus.Error));

                        foreach (var info in a.InterchangeHeader.Validate())
                            result.Details.AddRange(info.ToDetails(a.InterchangeHeaderIndex - 1, OperationStatus.Info));
                    }
                },
                MessageHandler = (s, a) =>
                {
                    result.Details.AddRange(a.ErrorContext.ToDetails(OperationStatus.Error));

                    var reference = a.GroupHeader?.GroupReferenceNumber_5;
                    if (!string.IsNullOrEmpty(reference) && groupIndexes.TryAdd(reference, a.GroupHeaderIndex - 1))
                    {
                        foreach (var info in a.GroupHeader!.Validate())
                            result.Details.AddRange(info.ToDetails(a.GroupHeaderIndex - 1, OperationStatus.Info));
                    }
                },
                TechnicalAck = EdiFabric.Core.Model.Ack.TechnicalAck.Enforce,
                GroupDuplicates = true,
                TransactionSetDuplicates = true,
                ValidationSettings = parameters.ToEdifactValidationSettings(interchange),
            };

            using (var ackMan = new EdifactAckMan(settings))
            {
                Publish(ackMan, interchange, parameters.EancomS3);
                result.LastIndex = ackMan.GetLastIndex();
            }

            return result;
        }

        protected override async Task<object> AckEdiAsync(Stream json, AckParams parameters, CancellationToken token)
        {
            var interchange = await EdiJson.DeserializeAsync<EdifactInterchange>(json, token).ConfigureAwait(false);
            var result = new List<EdifactInterchange>();
            var interchangeNumber = parameters.InterchangeRefNumber;
            var groupNumber = 1;
            var settings = parameters.ToEdifactAckSettings(interchange);

            settings.AckHandler = (s, a) =>
            {
                if (parameters.BatchAcks)
                {
                    if (result.Count == 0)
                        result.Add(a.InterchangeHeader.ToAckInterchange(interchangeNumber++));

                    result[0].Groups ??= new List<EdifactGroup> { a.GroupHeader.ToAckGroup(groupNumber++) };
                    result[0].Groups![0].Transactions!.Add(ToJson(a.Message, false)!);
                }
                else
                {
                    var ack = a.InterchangeHeader.ToAckInterchange(interchangeNumber++);
                    var group = a.GroupHeader.ToAckGroup(groupNumber++);
                    group.Transactions!.Add(ToJson(a.Message, false)!);
                    ack.Groups = new List<EdifactGroup> { group };
                    result.Add(ack);
                }
            };

            using (var ackMan = new EdifactAckMan(settings))
                Publish(ackMan, interchange, parameters.EancomS3);

            return result;
        }

        private static void Publish(EdifactAckMan ackMan, EdifactInterchange interchange, bool eancomS3)
        {
            if (interchange.UNB != null)
                ackMan.Publish(interchange.UNB);

            foreach (var group in interchange.Groups ?? new())
            {
                if (group.UNG != null)
                    ackMan.Publish(group.UNG);

                foreach (var transaction in group.Transactions ?? new())
                    ackMan.Publish(ToMessage(transaction, group.UNG, eancomS3));

                foreach (var trailer in group.UNETrailers ?? new())
                    ackMan.Publish(trailer);
            }

            foreach (var trailer in interchange.UNZTrailers ?? new())
                ackMan.Publish(trailer);
        }

        // The template of a transaction in the request, from its UNH.
        private static EdiMessage ToMessage(object? transaction, UNG? ung, bool eancomS3)
        {
            var json = transaction.AsTransaction("interchange");
            var id = ((JsonElement?)json).Get("UNH").Get("MessageIdentifier_02") ?? throw new InvalidDataException("UNH MessageIdentifier_02 was not found.");
            var version = id.Get("MessageVersionNumber_02").Text() + id.Get("MessageReleaseNumber_03").Text();
            if (string.IsNullOrEmpty(version) && ung?.MESSAGEVERSION_7 != null)
                version = ung.MESSAGEVERSION_7.MessageVersionNumber_1 + ung.MESSAGEVERSION_7.MessageReleaseNumber_2;

            var eancom = (id.Get("AssociationAssignedCode_05").Text() ?? "").StartsWith("EAN", StringComparison.Ordinal);
            var type = EdiTemplates.Find("EDIFACT", id.Get("MessageType_01").Text(), version, json.Model(), eancom, eancomS3);

            return json.ToMessage(type);
        }

        private static Type FindType(UNH unh, UNG? ung, string? model, bool eancomS3)
        {
            var id = unh.MessageIdentifier_02;
            var version = id?.MessageVersionNumber_02 + id?.MessageReleaseNumber_03;
            if (string.IsNullOrEmpty(version) && ung?.MESSAGEVERSION_7 != null)
                version = ung.MESSAGEVERSION_7.MessageVersionNumber_1 + ung.MESSAGEVERSION_7.MessageReleaseNumber_2;

            var eancom = (id?.AssociationAssignedCode_05 ?? "").StartsWith("EAN", StringComparison.Ordinal);
            return EdiTemplates.Find("EDIFACT", id?.MessageType_01, version, model, eancom, eancomS3);
        }
    }
}
