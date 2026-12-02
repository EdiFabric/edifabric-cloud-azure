using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text;
using EdiFabric.Core.Model.Ack;
using EdiFabric.Core.Model.Edi;
using EdiFabric.Core.Model.Edi.X12;
using EdiFabric.Framework;
using EdiFabric.Framework.Readers;
using EdiFabric.Framework.Writers;
using EdiFabric.Plugins.Acknowledgments.X12.Model;
using X12AckSettings = EdiFabric.Plugins.Acknowledgments.X12.Model.AckSettings;
using EdifactAckSettings = EdiFabric.Plugins.Acknowledgments.Edifact.Model.AckSettings;

// The query parameters of the operations, with the names of EdiNation InHouse and the hosted EdiNation API.
namespace EdiFabric.Api.DotNet
{
    /// <summary>The query parameters of POST /{standard}/read.</summary>
    public class ReadParams
    {
        /// <summary>The encoding of the EDI file. The default is utf-8.</summary>
        public string? CharSet { get; set; }
        /// <summary>Whether to continue reading after a corrupt interchange.</summary>
        public bool ContinueOnError { get; set; }
        /// <summary>EANCOM syntax 3 instead of 4, for EANCOM transactions.</summary>
        public bool EancomS3 { get; set; }
        /// <summary>Whether to leave null values out of the JSON.</summary>
        public bool IgnoreNullValues { get; set; }
        /// <summary>The template assembly to use, such as the name of a class library in the templates folder.</summary>
        public string? Model { get; set; }

        internal X12ReaderSettings ToX12ReaderSettings() => new() { Encoding = EdiEncoding.Get(CharSet), ContinueOnError = ContinueOnError };

        internal EdifactReaderSettings ToEdifactReaderSettings() => new() { Encoding = EdiEncoding.Get(CharSet), ContinueOnError = ContinueOnError, EancomS3IsDefault = EancomS3 };

        internal Hl7ReaderSettings ToHl7ReaderSettings() => new() { Encoding = EdiEncoding.Get(CharSet), ContinueOnError = ContinueOnError };

        internal VdaReaderSettings ToVdaReaderSettings() => new() { Encoding = EdiEncoding.Get(CharSet), ContinueOnError = ContinueOnError };
    }

    /// <summary>The query parameters of POST /{standard}/write.</summary>
    public class WriteParams
    {
        /// <summary>The Content-Type of the response. The default is application/octet-stream with the charSet.</summary>
        public string? ContentType { get; set; }
        /// <summary>The encoding of the EDI file. The default is utf-8.</summary>
        public string? CharSet { get; set; }
        /// <summary>Whether to keep blank data elements instead of trimming them.</summary>
        public bool PreserveWhitespace { get; set; }
        /// <summary>The postfix after each segment separator, for example %0D%0A for a new line. By default, there is none.</summary>
        // A postfix such as %0D%0A decodes to whitespace, which ASP.NET Core would otherwise bind as null.
        [DisplayFormat(ConvertEmptyStringToNull = false)]
        public string? Postfix { get; set; }
        /// <summary>EANCOM syntax 3 instead of 4, for EANCOM transactions.</summary>
        public bool EancomS3 { get; set; }
        /// <summary>Whether the data element and repetition separators are the same, as in IATA. EDIFACT only.</summary>
        public bool SameRepetionAndDataElement { get; set; }
        /// <summary>NCPDP only: leave out the G1 and the transaction reference number of single transactions.</summary>
        public bool NoG1 { get; set; }
        /// <summary>NCPDP only: the message in the transmission trailer.</summary>
        public string? TrailerMessage { get; set; }

        public string ToContentType()
        {
            if (!string.IsNullOrEmpty(ContentType))
                return ContentType;

            return $"application/octet-stream; charset={(string.IsNullOrEmpty(CharSet) ? "utf-8" : CharSet)}";
        }

        internal X12WriterSettings ToX12WriterSettings(X12Interchange interchange) => new(interchange.ToSeparators())
        {
            Encoding = EdiEncoding.Get(CharSet),
            Postfix = Postfix,
            PreserveWhitespace = PreserveWhitespace,
        };

        internal EdifactWriterSettings ToEdifactWriterSettings(EdifactInterchange interchange) => new(interchange.ToSeparators(SameRepetionAndDataElement))
        {
            Encoding = EdiEncoding.Get(CharSet),
            Postfix = Postfix,
            PreserveWhitespace = PreserveWhitespace,
        };

        internal Hl7WriterSettings ToHl7WriterSettings() => new()
        {
            Encoding = EdiEncoding.Get(CharSet),
            Postfix = Postfix,
            PreserveWhitespace = PreserveWhitespace,
        };
    }

    /// <summary>The query parameters of POST /{standard}/validate.</summary>
    public class ValidateParams
    {
        /// <summary>The characters allowed in alphanumeric data elements, instead of the standard's syntax set.</summary>
        public string? SyntaxSet { get; set; }
        /// <summary>The decimal point of EDIFACT, . or ,. The default is . .</summary>
        public string? DecimalPoint { get; set; }
        /// <summary>Whether to skip the validation of the trailers.</summary>
        public bool SkipTrailer { get; set; }
        /// <summary>EANCOM syntax 3 instead of 4, for EANCOM transactions.</summary>
        public bool EancomS3 { get; set; }
        /// <summary>Whether to validate the structure only (SNIP level 1).</summary>
        public bool StructureOnly { get; set; }
        /// <summary>X12 only: validate alphanumeric data elements with the Basic syntax set instead of the Extended one.</summary>
        public bool BasicSyntax { get; set; }

        private ValidationLevel Level => StructureOnly ? ValidationLevel.SyntaxOnly_SNIP1 : ValidationLevel.InterSegment_SNIP4;

        internal ValidationSettings ToX12ValidationSettings() => new()
        {
            SyntaxSet = EdiSyntax.ForX12(BasicSyntax, SyntaxSet),
            SkipTrailerValidation = SkipTrailer,
            ValidationLevel = Level,
        };

        internal ValidationSettings ToEdifactValidationSettings(EdifactInterchange interchange) => new()
        {
            SyntaxSet = EdiSyntax.ForEdifact(interchange, SyntaxSet),
            DecimalPoint = DecimalPoint == "," ? ',' : '.',
            SkipTrailerValidation = SkipTrailer,
            ValidationLevel = Level,
        };

        internal ValidationSettings ToHl7ValidationSettings() => new()
        {
            SyntaxSet = string.IsNullOrEmpty(SyntaxSet) ? new EdiFabric.Core.Model.Hl7.Default() : new CustomSyntax(SyntaxSet),
            SkipTrailerValidation = SkipTrailer,
            ValidationLevel = Level,
        };

        internal ValidationSettings ToNcpdpValidationSettings() => new()
        {
            SyntaxSet = string.IsNullOrEmpty(SyntaxSet) ? new EdiFabric.Core.Model.Telco.Default() : new CustomSyntax(SyntaxSet),
            SkipTrailerValidation = SkipTrailer,
            ValidationLevel = Level,
        };

        internal ValidationSettings ToVdaValidationSettings() => new()
        {
            SyntaxSet = string.IsNullOrEmpty(SyntaxSet) ? null : new CustomSyntax(SyntaxSet),
            SkipTrailerValidation = SkipTrailer,
            ValidationLevel = Level,
        };
    }

    /// <summary>The query parameters of POST /x12/ack and POST /edifact/ack.</summary>
    public class AckParams
    {
        /// <summary>The characters allowed in alphanumeric data elements, instead of the standard's syntax set.</summary>
        public string? SyntaxSet { get; set; }
        /// <summary>EANCOM syntax 3 instead of 4, for EANCOM transactions.</summary>
        public bool EancomS3 { get; set; }
        /// <summary>Whether to detect duplicate groups and transactions.</summary>
        public bool DetectDuplicates { get; set; }
        /// <summary>The technical acknowledgment (TA1 or the CONTRL for UNB): by the request flag, or supress or enforce.</summary>
        public string? TechnicalAck { get; set; }
        /// <summary>Whether to acknowledge valid transactions too (AK2 or UCM).</summary>
        public bool AckForValidTrans { get; set; }
        /// <summary>The transaction control number of the first acknowledgment. The default is 1.</summary>
        public int TranRefNumber { get; set; } = 1;
        /// <summary>The interchange control number of the first acknowledgment. The default is 1.</summary>
        public int InterchangeRefNumber { get; set; } = 1;
        /// <summary>Whether to put all acknowledgments in one interchange. The default is true.</summary>
        public bool BatchAcks { get; set; } = true;
        /// <summary>X12 only: validate alphanumeric data elements with the Basic syntax set instead of the Extended one.</summary>
        public bool BasicSyntax { get; set; }
        /// <summary>X12 only: P instead of E in AK901 for partially accepted groups.</summary>
        public bool Ak901isP { get; set; }
        /// <summary>X12 only: 997 (the default) or 999.</summary>
        public string? Ack { get; set; }

        internal X12AckSettings ToX12AckSettings() => new()
        {
            ValidationSettings = new ValidationSettings
            {
                ValidationLevel = ValidationLevel.InterSegment_SNIP4,
                SkipTrailerValidation = false,
                SyntaxSet = EdiSyntax.ForX12(BasicSyntax, SyntaxSet),
            },
            GenerateForValidMessages = AckForValidTrans,
            // ediFabric .NET takes the last control number used, and the first acknowledgment gets the next one.
            MessageControlNumber = TranRefNumber - 1,
            GroupDuplicates = DetectDuplicates,
            TransactionSetDuplicates = DetectDuplicates,
            TechnicalAck = ToTechnicalAck(),
            IncludeLoopId = true,
            Ak901ShouldBeP = Ak901isP,
            AckVersion = Ack == "999" ? AckVersion.Hipaa_999 : AckVersion.X12_997,
        };

        internal EdifactAckSettings ToEdifactAckSettings(EdifactInterchange interchange) => new()
        {
            ValidationSettings = new ValidationSettings
            {
                ValidationLevel = ValidationLevel.InterSegment_SNIP4,
                SkipTrailerValidation = false,
                SyntaxSet = EdiSyntax.ForEdifact(interchange, SyntaxSet),
            },
            GenerateForValidMessages = AckForValidTrans,
            MessageControlNumber = TranRefNumber - 1,
            GroupDuplicates = DetectDuplicates,
            TransactionSetDuplicates = DetectDuplicates,
            TechnicalAck = ToTechnicalAck(),
        };

        private TechnicalAck ToTechnicalAck() => TechnicalAck switch
        {
            "supress" or "suppress" => EdiFabric.Core.Model.Ack.TechnicalAck.Suppress,
            "enforce" => EdiFabric.Core.Model.Ack.TechnicalAck.Enforce,
            _ => EdiFabric.Core.Model.Ack.TechnicalAck.Default,
        };
    }

    /// <summary>Binds query parameters to a parameters class by property name, ignoring case. For hosts without model binding.</summary>
    public static class EdiQuery
    {
        public static T Bind<T>(IEnumerable<KeyValuePair<string, string?>>? query) where T : new()
        {
            var result = new T();
            if (query == null)
                return result;

            var properties = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanWrite)
                .ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

            foreach (var (key, value) in query)
            {
                if (value == null || !properties.TryGetValue(key, out var property))
                    continue;

                if (property.PropertyType == typeof(string))
                    property.SetValue(result, value);
                else if (property.PropertyType == typeof(bool) && bool.TryParse(value, out var flag))
                    property.SetValue(result, flag);
                else if (property.PropertyType == typeof(int) && int.TryParse(value, out var number))
                    property.SetValue(result, number);
            }

            return result;
        }
    }

    internal static class EdiEncoding
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        /// <summary>The encoding for charSet, UTF-8 without a byte order mark by default. An unknown charSet is the caller's mistake (400).</summary>
        public static Encoding Get(string? charSet)
        {
            if (string.IsNullOrEmpty(charSet) || string.Equals(charSet, "utf-8", StringComparison.OrdinalIgnoreCase))
                return Utf8;

            try
            {
                return Encoding.GetEncoding(charSet);
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException($"Invalid charSet '{charSet}'.", ex);
            }
        }
    }

    internal static class EdiSyntax
    {
        public static SyntaxSet ForX12(bool basicSyntax, string? syntaxSet)
        {
            if (!string.IsNullOrEmpty(syntaxSet))
                return new CustomSyntax(syntaxSet);

            return basicSyntax ? new Basic() : new Extended();
        }

        public static SyntaxSet? ForEdifact(EdifactInterchange? interchange, string? syntaxSet)
        {
            if (!string.IsNullOrEmpty(syntaxSet))
                return new CustomSyntax(syntaxSet);

            if (interchange?.UNB == null)
                return null;

            var syntax = interchange.UNB.SYNTAXIDENTIFIER_1?.SyntaxIdentifier_1;
            return string.Equals(syntax, "UNOA", StringComparison.Ordinal)
                ? new EdiFabric.Core.Model.Edi.Edifact.Unoa()
                : new EdiFabric.Core.Model.Edi.Edifact.Unob();
        }
    }
}
