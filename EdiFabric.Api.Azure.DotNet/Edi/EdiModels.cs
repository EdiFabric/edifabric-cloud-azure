using System.ComponentModel.DataAnnotations;
using EdiFabric.Core.Model.Edi.Edifact;
using EdiFabric.Core.Model.Edi.X12;
using EdiFabric.Core.Model.Hl7;
using EdiFabric.Core.Model.Telco;

// The JSON the API reads and writes: the same envelopes as EdiNation InHouse and the hosted EdiNation API,
// so clients keep working when only the URL changes. The transactions are the classes of the EDI templates.
namespace EdiFabric.Api.DotNet
{
    public static class OperationStatus
    {
        public const string Info = "info";
        public const string Warning = "warning";
        public const string Error = "error";
        public const string Success = "success";
    }

    public class OperationDetail
    {
        public int Index { get; set; }
        public int TransactionIndex { get; set; }
        public string? TransactionRef { get; set; }
        public string? SpecRef { get; set; }
        public string? SegmentId { get; set; }
        public string? DataElementId { get; set; }
        public int DataElementIndex { get; set; }
        public int CompositeIndex { get; set; }
        public int RepIndex { get; set; }
        public string? Value { get; set; }
        public string? Message { get; set; }
        public string? Status { get; set; }
    }

    /// <summary>The errors and warnings of an operation, with "error", "warning" or "success" as the overall status.</summary>
    public class OperationResult
    {
        public int LastIndex { get; set; }
        public List<OperationDetail> Details { get; } = new();

        public string Status
        {
            get
            {
                if (Details.Any(d => d.Status == OperationStatus.Error))
                    return OperationStatus.Error;

                if (Details.Any(d => d.Status == OperationStatus.Warning))
                    return OperationStatus.Warning;

                return OperationStatus.Success;
            }
        }
    }

    public class X12Interchange
    {
        public X12Interchange() : this('~', '*')
        {
        }

        public X12Interchange(char segmentDelimiter, char dataElementDelimiter)
        {
            SegmentDelimiter = segmentDelimiter;
            DataElementDelimiter = dataElementDelimiter;
        }

        [Required]
        public char SegmentDelimiter { get; set; }
        [Required]
        public char DataElementDelimiter { get; set; }
        [Required]
        public ISA? ISA { get; set; }
        public TA1? TA1 { get; set; }
        [Required]
        public List<X12Group>? Groups { get; set; }
        public List<IEA>? IEATrailers { get; set; }
        public OperationResult Result { get; set; } = new();
    }

    public class X12Group
    {
        [Required]
        public GS? GS { get; set; }
        [Required]
        public List<object>? Transactions { get; set; }
        public List<GE>? GETrailers { get; set; }
    }

    public class EdifactInterchange
    {
        public UNA? UNA { get; set; }
        [Required]
        public UNB? UNB { get; set; }
        [Required]
        public List<EdifactGroup>? Groups { get; set; }
        public List<UNZ>? UNZTrailers { get; set; }
        public OperationResult Result { get; set; } = new();
    }

    public class EdifactGroup
    {
        public UNG? UNG { get; set; }
        [Required]
        public List<object>? Transactions { get; set; }
        public List<UNE>? UNETrailers { get; set; }
    }

    public class Hl7Interchange
    {
        public FHS? FHS { get; set; }
        [Required]
        public List<Hl7Group>? Groups { get; set; }
        public List<FTS>? FTSTrailers { get; set; }
        public OperationResult Result { get; set; } = new();
    }

    public class Hl7Group
    {
        public BHS? BHS { get; set; }
        [Required]
        public List<object>? Transactions { get; set; }
        public List<BTS>? BTSTrailers { get; set; }
    }

    public class NcpdpTransmission
    {
        public TransmissionHeader? TransmissionHeader { get; set; }
        [Required]
        public List<object>? Transactions { get; set; }
        public TransmissionTrailer? TransmissionTrailer { get; set; }
        public OperationResult Result { get; set; } = new();
    }

    /// <summary>A VDA message: Id is its first record, such as 511 for 4905, and Value is the transaction.</summary>
    public class FlatMessage
    {
        public string? Id { get; set; }
        public object? Value { get; set; }
        public OperationResult Result { get; set; } = new();
    }
}
