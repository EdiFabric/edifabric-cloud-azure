using System.Reflection;
using System.Text.Json;
using EdiFabric.Core.Model.Edi;
using EdiFabric.Core.Model.Edi.ErrorContexts;
using EdiFabric.Core.Model.Edi.X12;
using EdiFabric.Framework.Readers;
using EdiFabric.Framework.Writers;
using EdiFabric.Plugins.Acknowledgments.X12.Model;
using X12AckMan = EdiFabric.Plugins.Acknowledgments.X12.AckMan;
using X12AckSettings = EdiFabric.Plugins.Acknowledgments.X12.Model.AckSettings;

namespace EdiFabric.Api.DotNet
{
    /// <summary>X12 and HIPAA: /x12/read, /x12/write, /x12/validate and /x12/ack.</summary>
    public sealed class X12Service : EdiService
    {
        public override string Standard => "x12";
        public override bool HasAck => true;

        protected override async Task<object> ReadEdiAsync(Stream input, ReadParams parameters, CancellationToken token)
        {
            var result = new List<X12Interchange>();
            X12Interchange? interchange = null;
            X12Group? group = null;

            using var reader = new X12Reader(input,
                (ISA isa, GS gs, ST st) => FindType(st.TransactionSetIdentifierCode_01, st.ImplementationConventionPreference_03, gs?.VersionAndRelease_8, parameters.Model).GetTypeInfo(),
                parameters.ToX12ReaderSettings());

            X12Interchange Current()
            {
                if (interchange == null)
                {
                    interchange = new X12Interchange(reader.Separators.Segment ?? '~', reader.Separators.DataElement);
                    result.Add(interchange);
                }

                return interchange;
            }

            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                switch (reader.Item)
                {
                    case ISA isa:
                        if (interchange != null)
                            interchange.Result.LastIndex = reader.CurrentSegmentIndex;

                        interchange = null;
                        group = null;
                        Current().ISA = isa;
                        break;

                    case GS gs:
                        group = new X12Group { GS = gs };
                        (Current().Groups ??= new()).Add(group);
                        break;

                    case EdiMessage message:
                        if (group == null)
                        {
                            group = new X12Group();
                            (Current().Groups ??= new()).Add(group);
                        }

                        (group.Transactions ??= new()).Add(ToJson(message, parameters.IgnoreNullValues)!);
                        if (message.HasErrors)
                            Current().Result.Details.AddRange(message.ErrorContext.ToDetails(OperationStatus.Error));
                        break;

                    case GE ge when group != null:
                        (group.GETrailers ??= new()).Add(ge);
                        break;

                    case IEA iea when interchange != null:
                        (interchange.IEATrailers ??= new()).Add(iea);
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
            var interchange = await EdiJson.DeserializeAsync<X12Interchange>(json, token).ConfigureAwait(false);
            if (interchange.ISA == null)
                throw new InvalidDataException("Invalid ISA.");

            using var output = new MemoryStream();
            using (var writer = new X12Writer(output, parameters.ToX12WriterSettings(interchange)))
            {
                await writer.WriteAsync(interchange.ISA).ConfigureAwait(false);

                if (interchange.Groups == null)
                    throw new InvalidDataException($"No groups in interchange {interchange.ISA.InterchangeControlNumber_13}.");

                foreach (var group in interchange.Groups)
                {
                    if (group?.GS == null)
                        throw new InvalidDataException("Invalid GS.");

                    await writer.WriteAsync(group.GS).ConfigureAwait(false);

                    if (group.Transactions == null)
                        throw new InvalidDataException($"No transactions in group {group.GS.GroupControlNumber_6}.");

                    foreach (var transaction in group.Transactions)
                        await writer.WriteAsync(ToMessage(transaction, group.GS), token).ConfigureAwait(false);
                }
            }

            return output.ToArray();
        }

        protected override async Task<OperationResult> ValidateEdiAsync(Stream json, ValidateParams parameters, CancellationToken token)
        {
            var interchange = await EdiJson.DeserializeAsync<X12Interchange>(json, token).ConfigureAwait(false);
            var result = new OperationResult();

            var settings = new X12AckSettings
            {
                AckHandler = (s, a) =>
                {
                    if (a.Message is TSTA1 ta1)
                    {
                        var detail = ta1.ToDetail(a.InterchangeHeaderIndex - 1, OperationStatus.Error);
                        if (detail != null)
                            result.Details.Add(detail);

                        foreach (var info in a.InterchangeHeader.Validate())
                            result.Details.AddRange(info.ToDetails(a.InterchangeHeaderIndex - 1, OperationStatus.Info));
                    }

                    if (a.Message is TS997 ack)
                    {
                        var detail = ack.ToDetail(a.GroupHeaderIndex - 1, OperationStatus.Error);
                        if (detail != null)
                            result.Details.Add(detail);

                        foreach (var info in a.GroupHeader.Validate())
                            result.Details.AddRange(info.ToDetails(a.GroupHeaderIndex - 1, OperationStatus.Info));
                    }
                },
                MessageHandler = (s, a) => result.Details.AddRange(a.ErrorContext.ToDetails(OperationStatus.Error)),
                AckVersion = AckVersion.X12_997,
                TechnicalAck = EdiFabric.Core.Model.Ack.TechnicalAck.Enforce,
                GroupDuplicates = true,
                TransactionSetDuplicates = true,
                ValidationSettings = parameters.ToX12ValidationSettings(),
            };

            using (var ackMan = new X12AckMan(settings))
            {
                Publish(ackMan, interchange);
                result.LastIndex = ackMan.GetLastIndex();
            }

            return result;
        }

        protected override async Task<object> AckEdiAsync(Stream json, AckParams parameters, CancellationToken token)
        {
            var interchange = await EdiJson.DeserializeAsync<X12Interchange>(json, token).ConfigureAwait(false);
            var result = new List<X12Interchange>();
            var interchangeNumber = parameters.InterchangeRefNumber;
            var groupNumber = 1;
            var settings = parameters.ToX12AckSettings();

            X12Interchange NewInterchange(ISA isa)
            {
                var ack = isa.ToAckInterchange(interchangeNumber++, settings.AckVersion, interchange.SegmentDelimiter, interchange.DataElementDelimiter);
                result.Add(ack);
                return ack;
            }

            settings.AckHandler = (s, a) =>
            {
                if (a.Message is TSTA1 ta1)
                {
                    var target = parameters.BatchAcks && result.Count > 0 ? result[0] : NewInterchange(a.InterchangeHeader);
                    target.TA1 = ta1.TA1;
                    return;
                }

                if (parameters.BatchAcks)
                {
                    var target = result.Count > 0 ? result[0] : NewInterchange(a.InterchangeHeader);
                    target.Groups ??= new List<X12Group> { a.GroupHeader.ToAckGroup(groupNumber++, settings.AckVersion) };
                    target.Groups[0].Transactions!.Add(ToJson(a.Message, false)!);
                }
                else
                {
                    var target = NewInterchange(a.InterchangeHeader);
                    var group = a.GroupHeader.ToAckGroup(groupNumber++, settings.AckVersion);
                    group.Transactions!.Add(ToJson(a.Message, false)!);
                    target.Groups = new List<X12Group> { group };
                }
            };

            using (var ackMan = new X12AckMan(settings))
                Publish(ackMan, interchange);

            return result;
        }

        private static void Publish(X12AckMan ackMan, X12Interchange interchange)
        {
            if (interchange.ISA != null)
                ackMan.Publish(interchange.ISA);

            foreach (var group in interchange.Groups ?? new())
            {
                if (group.GS != null)
                    ackMan.Publish(group.GS);

                foreach (var transaction in group.Transactions ?? new())
                    ackMan.Publish(ToMessage(transaction, group.GS));

                foreach (var trailer in group.GETrailers ?? new())
                    ackMan.Publish(trailer);
            }

            foreach (var trailer in interchange.IEATrailers ?? new())
                ackMan.Publish(trailer);
        }

        // The template of a transaction in the request: ST01 with the version in ST03, or in GS08.
        private static EdiMessage ToMessage(object? transaction, GS? gs)
        {
            var json = transaction.AsTransaction($"group {gs?.GroupControlNumber_6}");
            var st = ((JsonElement?)json).Get("ST") ?? throw new InvalidDataException("ST segment was not found.");
            var type = FindType(st.Get("TransactionSetIdentifierCode_01").Text(), st.Get("ImplementationConventionPreference_03").Text(),
                gs?.VersionAndRelease_8, json.Model());

            return json.ToMessage(type);
        }

        private static Type FindType(string? id, string? stVersion, string? gsVersion, string? model)
        {
            var version = string.IsNullOrEmpty(stVersion) ? gsVersion : stVersion;
            return EdiTemplates.Find("X12", id, version, model);
        }
    }
}
