using EdiFabric.Core.ErrorCodes;
using EdiFabric.Core.Model.Edi.Edifact;
using EdiFabric.Core.Model.Edi.ErrorContexts;
using EdiFabric.Core.Model.Edi.X12;

namespace EdiFabric.Api.DotNet
{
    /// <summary>The errors of ediFabric .NET as the OperationDetail items of an OperationResult, as EdiNation reports them.</summary>
    internal static class EdiErrors
    {
        public static IEnumerable<OperationDetail> ToDetails(this MessageErrorContext context, string status, bool isNcpdp = false)
        {
            foreach (var code in context.Codes)
            {
                yield return new OperationDetail
                {
                    Index = context.Index,
                    TransactionIndex = context.Index,
                    TransactionRef = context.ControlNumber,
                    Message = Trim(context.Message) ?? code.ToText(),
                    Status = status,
                    SpecRef = context.SpecRef ?? "ef",
                };
            }

            foreach (var segment in context.Errors)
            {
                foreach (var detail in segment.ToDetails(context.Index, status, isNcpdp))
                {
                    detail.TransactionIndex = context.Index;
                    detail.TransactionRef = context.ControlNumber;
                    yield return detail;
                }
            }
        }

        public static IEnumerable<OperationDetail> ToDetails(this SegmentErrorContext segment, int index, string status, bool isNcpdp = false)
        {
            foreach (var code in segment.Codes)
            {
                var message = code is SegmentErrorCode.UnexpectedSegment or SegmentErrorCode.UnrecognizedSegment
                    ? code.ToText(segment.Name, segment.LoopId)
                    : Trim(segment.Message) ?? code.ToText(segment.Name, segment.LoopId);

                yield return new OperationDetail
                {
                    Index = index + segment.Position - 1,
                    SegmentId = segment.Name,
                    Message = message,
                    Value = segment.Value,
                    Status = status,
                    SpecRef = segment.SpecRef ?? "ef",
                };
            }

            foreach (var error in segment.Errors)
            {
                yield return new OperationDetail
                {
                    Index = index + segment.Position - 1,
                    SegmentId = segment.Name,
                    Message = Trim(error.Message) ?? error.Code.ToText(),
                    DataElementIndex = error.Position,
                    DataElementId = isNcpdp ? error.Name : null,
                    CompositeIndex = error.ComponentPosition,
                    RepIndex = error.RepetitionPosition,
                    Value = error.Value,
                    Status = status,
                    SpecRef = segment.SpecRef ?? "ef",
                };
            }
        }

        public static OperationDetail ToDetail(this ReaderErrorContext context, string status) => new()
        {
            Index = context.Index,
            Message = context.ReaderErrorCode.ToText() + ". " + Trim(context.Message),
            Status = status,
            SpecRef = "ef",
        };

        public static OperationDetail? ToDetail(this TSTA1 ta1, int isaIndex, string status)
        {
            if (ta1.TA1 == null || ta1.TA1.InterchangeAcknowledgmentCode_4 == "A")
                return null;

            return new OperationDetail
            {
                Index = isaIndex,
                SegmentId = "ISA",
                Message = Ta1Text(ta1.TA1.InterchangeNoteCode_5),
                Status = status,
                SpecRef = "ISA" + isaIndex,
            };
        }

        public static OperationDetail? ToDetail(this TS997 ack, int gsIndex, string status)
        {
            var ak9 = ack.AK9;
            if (ak9 == null || ak9.FunctionalGroupAcknowledgeCode_01 == "A")
                return null;

            return GroupDetail(gsIndex, status, ak9.FunctionalGroupSyntaxErrorCode_05, ak9.FunctionalGroupSyntaxErrorCode_06,
                ak9.FunctionalGroupSyntaxErrorCode_07, ak9.FunctionalGroupSyntaxErrorCode_08, ak9.FunctionalGroupSyntaxErrorCode_09);
        }

        public static IEnumerable<OperationDetail> ToDetails(this TSCONTRL contrl, int unbIndex, IReadOnlyDictionary<string, int> groupIndexes, string status)
        {
            if (contrl.UCI?.Actioncoded_04 == "4")
            {
                yield return new OperationDetail
                {
                    Index = unbIndex,
                    SegmentId = "UNB",
                    Message = ContrlText(contrl.UCI.Syntaxerrorcoded_05) + " in " + contrl.UCI.Servicesegmenttagcoded_06,
                    Status = status,
                    SpecRef = "UNB" + unbIndex,
                };
            }

            foreach (var group in contrl.UCFLoop ?? new())
            {
                if (group.UCF?.Actioncoded_04 != "4")
                    continue;

                var groupIndex = group.UCF.Groupreferencenumber_01 != null && groupIndexes.TryGetValue(group.UCF.Groupreferencenumber_01, out var index)
                    ? index
                    : unbIndex;

                yield return new OperationDetail
                {
                    Index = groupIndex,
                    SegmentId = "UNG",
                    Message = ContrlText(group.UCF.Syntaxerrorcoded_05) + " in " + group.UCF.Servicesegmenttagcoded_06,
                    Status = status,
                    SpecRef = "UNG" + groupIndex,
                };
            }
        }

        private static OperationDetail? GroupDetail(int gsIndex, string status, params string?[] codes)
        {
            var message = string.Concat(codes.Where(c => !string.IsNullOrEmpty(c)).Select(c => Ak9Text(c!) + " "));
            if (string.IsNullOrEmpty(message))
                return null;

            return new OperationDetail
            {
                Index = gsIndex,
                SegmentId = "GS",
                Message = message,
                Status = status,
                SpecRef = "GS" + gsIndex,
            };
        }

        // Long messages are broken into lines of 200 characters.
        private static string? Trim(string? message)
        {
            const int max = 200;
            if (string.IsNullOrEmpty(message) || message.Length <= max)
                return message;

            return string.Join("\n", message.Chunk(max).Select(c => new string(c)));
        }

        private static string ToText(this ReaderErrorCode code) => code switch
        {
            ReaderErrorCode.InvalidSpecOrAssembly => "Transaction set is not supported",
            ReaderErrorCode.Unknown => "Parsing failed",
            ReaderErrorCode.InvalidControlStructure => "Invalid control structure (ISA or IEA failure)",
            ReaderErrorCode.ImproperEndOfFile => "Improper end of control segments",
            ReaderErrorCode.InvalidInterchangeContent => "Invalid interchange content (GS or GE failure)",
            _ => code.ToString(),
        };

        private static string ToText(this SegmentErrorCode code, string? segmentId, string? loopId) => code switch
        {
            SegmentErrorCode.RequiredSegmentMissing => $"Mandatory segment {segmentId} missing",
            SegmentErrorCode.LoopExceedsMaximumUse => $"Loop {loopId} occurs over maximum times",
            SegmentErrorCode.SegmentExceedsMaximumUse => $"Segment {segmentId} exceeds maximum use",
            SegmentErrorCode.UnrecognizedSegment => $"Unrecognized segment with ID={segmentId}. Ensure that the segment is expected at this position according to the specification.",
            SegmentErrorCode.UnexpectedSegment => $"Unexpected segment with ID={segmentId}. Ensure that the segment is expected at this position according to the specification.",
            SegmentErrorCode.SegmentNotInProperSequence => $"Segment {segmentId} not in proper sequence",
            SegmentErrorCode.LoopBelowMinimumUse => $"Loop {loopId} occurs under minimum times",
            SegmentErrorCode.SegmentBelowMinimumUse => $"Segment {segmentId} occurs under minimum times",
            _ => code.ToString(),
        };

        private static string ToText(this DataElementErrorCode code) => code switch
        {
            DataElementErrorCode.RequiredDataElementMissing => "Mandatory data element missing",
            DataElementErrorCode.ConditionalRequiredDataElementMissing => "Conditional required data element missing",
            DataElementErrorCode.TooManyDataElements => "Too many data elements",
            DataElementErrorCode.DataElementTooShort => "Data element is too short",
            DataElementErrorCode.DataElementTooLong => "Data element is too long",
            DataElementErrorCode.InvalidCharacterInDataElement => "Invalid character in data element",
            DataElementErrorCode.InvalidCodeValue => "Invalid code value",
            DataElementErrorCode.InvalidDate => "Invalid date",
            DataElementErrorCode.InvalidTime => "Invalid time",
            DataElementErrorCode.ExclusionConditionViolated => "Exclusion condition violated",
            DataElementErrorCode.TooManyRepetitions => "Too many repetitions",
            DataElementErrorCode.TooManyComponents => "Too many components",
            DataElementErrorCode.TooFewRepetitions => "Too few repetitions",
            _ => code.ToString(),
        };

        private static string ToText(this MessageErrorCode code) => code switch
        {
            MessageErrorCode.TransactionSetNotSupported or MessageErrorCode.FunctionalGroupVersionNotSupported => "Transaction set not supported",
            MessageErrorCode.MessageTrailerMissing => "Transaction set trailer missing",
            MessageErrorCode.ControlNumberNotMatching => "Transaction set control number in header and trailer do not match",
            MessageErrorCode.SegmentsCountNotMatching => "Number of included segments does not match actual count",
            MessageErrorCode.MessageWithErrors => "One or more segments in error",
            MessageErrorCode.MissingOrInvalidTransactionSet => "Missing or invalid transaction set identifier",
            MessageErrorCode.DuplicateMessageControlNumber or MessageErrorCode.MissingOrInvalidControlNumber => "Transaction set control number not unique ",
            _ => code.ToString(),
        };

        private static string Ak9Text(string code) => code switch
        {
            "1" => "The functional group not supported",
            "2" => "Functional group version not supported",
            "3" => "Functional group trailer missing",
            "4" => "Group control number in the functional group header and trailer do not agree",
            "5" => "Number of included transaction sets does not match actual count",
            "6" => "Group control number violates syntax (a duplicate group control number may have occurred)",
            _ => "997 AK9 code " + code,
        };

        private static string Ta1Text(string? code) => code switch
        {
            "001" => "The interchange control numbers in the header ISA 13 and trailer IEA02 do not match",
            "003" => "The version of the controls is not supported",
            "005" => "Invalid Interchange ID Qualifier for Sender",
            "006" => "Invalid Interchange Sender ID",
            "007" => "Invalid Interchange ID Qualifier for Receiver",
            "008" => "Invalid Interchange Receiver ID",
            "010" => "Invalid Authorization Information Qualifier value",
            "011" => "Invalid Authorization Information value",
            "012" => "Invalid Security Information Qualifier value",
            "013" => "Invalid Security Information value",
            "014" => "Invalid Interchange Date value",
            "015" => "Invalid Interchange Time value",
            "016" => "Invalid Interchange Standards Identifier value",
            "018" => "Invalid Interchange Control Number value",
            "019" => "Invalid Acknowledgment Requested value",
            "020" => "Invalid Test Indicator value",
            "021" => "Invalid control reference of included groups value",
            "022" => "Invalid Control Structure (e.g., Invalid ISA or IEA segment)",
            "023" => "Improper (Premature) End-of-File (Transmission)",
            "024" => "Invalid Interchange Content (e.g., Invalid GS or GE segment)",
            "025" => "Duplicate Interchange Control Number",
            "027" => "Invalid Component Element Separator",
            _ => "TA1 code " + code,
        };

        private static string ContrlText(string? code) => code switch
        {
            "12" => "Invalid value",
            "13" => "Missing",
            "15" => "Not supported in this position",
            "16" => "Too many constituents",
            "18" => "Unspecified error",
            "21" => "Invalid character(s)",
            "26" => "Duplicate detected",
            "28" => "References do not match",
            "29" => "Control count does not match the number of instances received",
            "30" => "Groups and messages/packages mixed",
            "31" => "More than one message type in the group",
            "32" => "Lower level empty",
            "33" => "Invalid occurrence outside message, package, or group",
            "35" => "Too many data element or segment repetitions",
            "36" => "Too many segment group repetitions",
            "37" => "Invalid type of character(s)",
            "38" => "A missing digit in front of the decimal sign",
            "39" => "Data element too long",
            "40" => "Data element too short",
            "45" => "Trailing separator",
            "46" => "Character set not supported",
            "47" => "Envelope functionality not supported",
            _ => "CONTRL code " + code,
        };
    }
}
