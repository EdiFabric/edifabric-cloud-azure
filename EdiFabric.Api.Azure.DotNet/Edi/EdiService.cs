using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using EdiFabric.Core.Model.Edi;

namespace EdiFabric.Api.DotNet
{
    /// <summary>
    /// The operations of one EDI standard, as EdiNation InHouse had them: read EDI to JSON, write JSON to EDI, validate the JSON,
    /// and generate acknowledgments from it. Every operation is one ediFabric .NET operation for the license.
    /// </summary>
    public abstract class EdiService
    {
        /// <summary>The path segment of the standard: x12, edifact, hl7, ncpdp or vda.</summary>
        public abstract string Standard { get; }

        /// <summary>Whether the standard has acknowledgments (X12 and EDIFACT).</summary>
        public virtual bool HasAck => false;

        /// <summary>Reads an EDI stream into a JSON array of interchanges, with the errors of each in its Result.</summary>
        public async Task<string> ReadAsync(Stream input, ReadParams parameters, CancellationToken token = default)
        {
            EdiLicense.Ensure();
            var result = await ReadEdiAsync(input, parameters, token).ConfigureAwait(false);
            return EdiJson.Serialize(result, parameters.IgnoreNullValues);
        }

        /// <summary>Writes the JSON of an interchange to EDI.</summary>
        public async Task<byte[]> WriteAsync(Stream json, WriteParams parameters, CancellationToken token = default)
        {
            EdiLicense.Ensure();
            return await WriteEdiAsync(json, parameters, token).ConfigureAwait(false);
        }

        /// <summary>Validates the JSON of an interchange, and returns an OperationResult.</summary>
        public async Task<string> ValidateAsync(Stream json, ValidateParams parameters, CancellationToken token = default)
        {
            EdiLicense.Ensure();
            var result = await ValidateEdiAsync(json, parameters, token).ConfigureAwait(false);
            return EdiJson.Serialize(result, false);
        }

        /// <summary>Generates the acknowledgments for the JSON of an interchange, as a JSON array of interchanges.</summary>
        public async Task<string> AckAsync(Stream json, AckParams parameters, CancellationToken token = default)
        {
            if (!HasAck)
                throw new InvalidDataException($"There are no acknowledgments for {Standard}.");

            EdiLicense.Ensure();
            var result = await AckEdiAsync(json, parameters, token).ConfigureAwait(false);
            return EdiJson.Serialize(result, false);
        }

        protected abstract Task<object> ReadEdiAsync(Stream input, ReadParams parameters, CancellationToken token);
        protected abstract Task<byte[]> WriteEdiAsync(Stream json, WriteParams parameters, CancellationToken token);
        protected abstract Task<OperationResult> ValidateEdiAsync(Stream json, ValidateParams parameters, CancellationToken token);
        protected virtual Task<object> AckEdiAsync(Stream json, AckParams parameters, CancellationToken token) => throw new NotSupportedException();

        /// <summary>A transaction for the JSON output, with the template assembly in Model, as EdiNation had it.</summary>
        protected static JsonNode? ToJson(EdiMessage message, bool ignoreNullValues)
        {
            var node = JsonSerializer.SerializeToNode(message, message.GetType(), EdiJson.Options(ignoreNullValues));
            if (node is not JsonObject json)
                return node;

            var result = new JsonObject { ["Model"] = message.GetType().Assembly.GetName().Name };
            foreach (var property in json.ToList())
            {
                json.Remove(property.Key);
                result[property.Key] = property.Value;
            }

            return result;
        }
    }

    public static class EdiJson
    {
        private static readonly JsonSerializerOptions WithNulls = new() { PropertyNamingPolicy = null };
        private static readonly JsonSerializerOptions WithoutNulls = new() { PropertyNamingPolicy = null, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        private static readonly JsonSerializerOptions Input = new() { PropertyNameCaseInsensitive = true, AllowTrailingCommas = true };

        internal static JsonSerializerOptions Options(bool ignoreNullValues) => ignoreNullValues ? WithoutNulls : WithNulls;

        public static string Serialize(object value, bool ignoreNullValues) => JsonSerializer.Serialize(value, value.GetType(), Options(ignoreNullValues));

        /// <summary>The envelope in the request body. Invalid JSON is the caller's mistake (400).</summary>
        public static async Task<T> DeserializeAsync<T>(Stream json, CancellationToken token)
        {
            try
            {
                return await JsonSerializer.DeserializeAsync<T>(json, Input, token).ConfigureAwait(false)
                    ?? throw new InvalidDataException($"Invalid {typeof(T).Name}.");
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"Invalid {typeof(T).Name}: {ex.Message}", ex);
            }
        }

        /// <summary>A transaction of the request as its template class.</summary>
        internal static EdiMessage ToMessage(this JsonElement json, Type type)
        {
            try
            {
                return JsonSerializer.Deserialize(json.GetRawText(), type, Input) as EdiMessage
                    ?? throw new InvalidDataException($"The transaction isn't a {type.Name}.");
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"The transaction can't be read as {type.FullName}: {ex.Message}", ex);
            }
        }

        /// <summary>A transaction of the request, which must be a JSON object.</summary>
        internal static JsonElement AsTransaction(this object? transaction, string where)
        {
            if (transaction is JsonElement { ValueKind: JsonValueKind.Object } json)
                return json;

            throw new InvalidDataException($"Invalid transaction in {where}.");
        }

        /// <summary>A property of a JSON object, matched without case.</summary>
        internal static JsonElement? Get(this JsonElement? json, string name)
        {
            if (json is not { ValueKind: JsonValueKind.Object } element)
                return null;

            if (element.TryGetProperty(name, out var exact))
                return exact;

            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                    return property.Value;
            }

            return null;
        }

        internal static JsonElement? Get(this JsonElement json, string name) => ((JsonElement?)json).Get(name);

        internal static string? Text(this JsonElement? json) => json is { ValueKind: JsonValueKind.String } element
            ? element.GetString()
            : json is { ValueKind: JsonValueKind.Number } number ? number.GetRawText() : null;

        /// <summary>The Model of a transaction: the template assembly to use.</summary>
        internal static string? Model(this JsonElement json) => ((JsonElement?)json).Get("Model").Text();
    }
}
