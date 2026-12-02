using EdiFabric.Core.Model.Edi.Edifact;
using EdiFabric.Core.Model.Edi.X12;
using EdiFabric.Core.Model.Hl7;
using EdiFabric.Framework;
using EdiFabric.Plugins.Acknowledgments.X12.Model;

namespace EdiFabric.Api.DotNet
{
    /// <summary>The separators of the JSON envelopes, and the envelopes of the acknowledgments.</summary>
    internal static class EdiEnvelopes
    {
        public static Separators ToSeparators(this X12Interchange interchange)
        {
            if (interchange.ISA == null)
                throw new InvalidDataException("Invalid ISA.");

            var result = Separators.X12;
            result.Segment = interchange.SegmentDelimiter;
            result.DataElement = interchange.DataElementDelimiter;
            result.ComponentDataElement = ':';

            if (TryGetSeparator(interchange.ISA.ComponentElementSeparator_16, out var component))
                result.ComponentDataElement = component;

            if (TryGetSeparator(interchange.ISA.InterchangeControlStandardsIdentifier_11, out var repetition))
                result.RepetitionDataElement = repetition;

            return result;
        }

        public static Separators ToSeparators(this EdifactInterchange interchange, bool sameRepetitionAndDataElement)
        {
            var result = Separators.Edifact;
            var una = interchange.UNA;
            if (una != null)
            {
                if (!char.IsLetterOrDigit(una.Segment))
                    result.Segment = una.Segment;
                if (!char.IsLetterOrDigit(una.ComponentDataElement))
                    result.ComponentDataElement = una.ComponentDataElement;
                if (!char.IsLetterOrDigit(una.DataElement))
                    result.DataElement = una.DataElement;
                if (!char.IsLetterOrDigit(una.ReleaseIndicator))
                    result.Escape = una.ReleaseIndicator;
                if (!char.IsLetterOrDigit(una.DecimalNotation))
                    result.DecimalPoint = una.DecimalNotation;
            }

            if (sameRepetitionAndDataElement)
                result.RepetitionDataElement = result.DataElement;

            return result;
        }

        public static Separators ToSeparators(this FHS fhs) => ToHl7Separators(fhs.FieldSeparator_01, fhs.FileEncodingCharacters_02, "FHS");

        public static Separators ToSeparators(this BHS bhs) => ToHl7Separators(bhs.FieldSeparator_01, bhs.BatchEncodingCharacters_02, "BHS");

        /// <summary>The HL7 separators of MSH-1 and MSH-2, or of FHS and BHS.</summary>
        public static Separators ToHl7Separators(string? field, string? characters, string segment = "MSH")
        {
            if (string.IsNullOrEmpty(field) || string.IsNullOrEmpty(characters) || characters.Length < 4)
                throw new InvalidDataException($"Invalid {segment}: the field separator and the 4 encoding characters are required.");

            var result = Separators.Hl7;
            if (!char.IsLetterOrDigit(field[0]))
                result.DataElement = field[0];
            if (!char.IsLetterOrDigit(characters[0]))
                result.ComponentDataElement = characters[0];
            if (!char.IsLetterOrDigit(characters[1]))
                result.RepetitionDataElement = characters[1];
            if (!char.IsLetterOrDigit(characters[2]))
                result.Escape = characters[2];
            if (!char.IsLetterOrDigit(characters[3]))
                result.SubComponent = characters[3];

            return result;
        }

        public static X12Interchange ToAckInterchange(this ISA isa, int controlNumber, AckVersion ackVersion, char segmentDelimiter, char dataElementDelimiter) => new(segmentDelimiter, dataElementDelimiter)
        {
            ISA = new ISA
            {
                AuthorizationInformationQualifier_1 = "00",
                AuthorizationInformation_2 = "".PadRight(10),
                SecurityInformationQualifier_3 = "00",
                SecurityInformation_4 = "".PadRight(10),
                SenderIDQualifier_5 = (isa.ReceiverIDQualifier_7 ?? "").PadRight(2),
                InterchangeSenderID_6 = (isa.InterchangeReceiverID_8 ?? "").PadRight(15),
                ReceiverIDQualifier_7 = (isa.SenderIDQualifier_5 ?? "").PadRight(2),
                InterchangeReceiverID_8 = (isa.InterchangeSenderID_6 ?? "").PadRight(15),
                InterchangeDate_9 = DateTime.Now.ToString("yyMMdd"),
                InterchangeTime_10 = DateTime.Now.ToString("HHmm"),
                InterchangeControlStandardsIdentifier_11 = "^",
                InterchangeControlVersionNumber_12 = ackVersion == AckVersion.Hipaa_999 ? "00501" : "00401",
                InterchangeControlNumber_13 = controlNumber.ToString().PadLeft(9, '0'),
                AcknowledgementRequested_14 = "0",
                UsageIndicator_15 = isa.UsageIndicator_15,
                ComponentElementSeparator_16 = ":",
            },
        };

        public static X12Group ToAckGroup(this GS gs, int controlNumber, AckVersion ackVersion) => new()
        {
            GS = new GS
            {
                CodeIdentifyingInformationType_1 = "FA",
                SenderIDCode_2 = gs.ReceiverIDCode_3,
                ReceiverIDCode_3 = gs.SenderIDCode_2,
                Date_4 = DateTime.Now.ToString("yyyyMMdd"),
                Time_5 = DateTime.Now.ToString("HHmm"),
                GroupControlNumber_6 = controlNumber.ToString(),
                TransactionTypeCode_7 = "X",
                VersionAndRelease_8 = ackVersion switch
                {
                    AckVersion.Hipaa_999 => "005010X231A1",
                    AckVersion.Hipaa_997 => "005010X230",
                    _ => "004010",
                },
            },
            Transactions = new List<object>(),
        };

        public static EdifactInterchange ToAckInterchange(this UNB unb, int controlNumber)
        {
            var result = new UNB
            {
                DATEANDTIMEOFPREPARATION_4 = new S004
                {
                    Date_1 = DateTime.Now.ToString("yyMMdd"),
                    Time_2 = DateTime.Now.ToString("HHmm"),
                },
                InterchangeControlReference_5 = controlNumber.ToString(),
                AcknowledgementRequest_9 = unb.AcknowledgementRequest_9,
                TestIndicator_11 = unb.TestIndicator_11,
            };

            if (unb.SYNTAXIDENTIFIER_1 != null)
                result.SYNTAXIDENTIFIER_1 = new S001
                {
                    SyntaxIdentifier_1 = unb.SYNTAXIDENTIFIER_1.SyntaxIdentifier_1,
                    SyntaxVersionNumber_2 = unb.SYNTAXIDENTIFIER_1.SyntaxVersionNumber_2,
                };

            if (unb.INTERCHANGERECIPIENT_3 != null)
                result.INTERCHANGESENDER_2 = new S002
                {
                    InterchangeSenderIdentification_1 = unb.INTERCHANGERECIPIENT_3.InterchangeRecipientIdentification_1,
                    IdentificationCodeQualifier_2 = unb.INTERCHANGERECIPIENT_3.IdentificationCodeQualifier_2,
                    InterchangeSenderInternalIdentification_3 = unb.INTERCHANGERECIPIENT_3.InterchangeRecipientInternalIdentification_3,
                };

            if (unb.INTERCHANGESENDER_2 != null)
                result.INTERCHANGERECIPIENT_3 = new S003
                {
                    InterchangeRecipientIdentification_1 = unb.INTERCHANGESENDER_2.InterchangeSenderIdentification_1,
                    IdentificationCodeQualifier_2 = unb.INTERCHANGESENDER_2.IdentificationCodeQualifier_2,
                    InterchangeRecipientInternalIdentification_3 = unb.INTERCHANGESENDER_2.InterchangeSenderInternalIdentification_3,
                };

            return new EdifactInterchange { UNB = result };
        }

        public static EdifactGroup ToAckGroup(this UNG? ung, int controlNumber)
        {
            var result = new EdifactGroup { Transactions = new List<object>() };
            if (ung?.APPLICATIONSENDERIDENTIFICATION_2 == null || ung.APPLICATIONRECIPIENTIDENTIFICATION_3 == null)
                return result;

            result.UNG = new UNG
            {
                MessageGroupIdentification_1 = "CONTRL",
                APPLICATIONSENDERIDENTIFICATION_2 = new S006
                {
                    ApplicationSenderIdentification_1 = ung.APPLICATIONRECIPIENTIDENTIFICATION_3.ApplicationRecipientIdentification_1,
                    IdentificationCodeQualifier_2 = ung.APPLICATIONRECIPIENTIDENTIFICATION_3.IdentificationCodeQualifier_2,
                },
                APPLICATIONRECIPIENTIDENTIFICATION_3 = new S007
                {
                    ApplicationRecipientIdentification_1 = ung.APPLICATIONSENDERIDENTIFICATION_2.ApplicationSenderIdentification_1,
                    IdentificationCodeQualifier_2 = ung.APPLICATIONSENDERIDENTIFICATION_2.IdentificationCodeQualifier_2,
                },
                DATEANDTIMEOFPREPARATION_4 = new S004
                {
                    Date_1 = DateTime.Now.ToString("yyMMdd"),
                    Time_2 = DateTime.Now.ToString("HHmm"),
                },
                GroupReferenceNumber_5 = controlNumber.ToString(),
                ControllingAgency_6 = ung.ControllingAgency_6,
            };

            return result;
        }

        private static bool TryGetSeparator(string? value, out char separator)
        {
            separator = default;
            return !string.IsNullOrEmpty(value) && value.Length == 1 && !char.IsLetterOrDigit(separator = value[0]);
        }
    }
}
