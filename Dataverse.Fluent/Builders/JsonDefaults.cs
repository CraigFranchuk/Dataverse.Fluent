using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Shared, cached <see cref="JsonSerializerOptions"/> instances used across builders.
/// <see cref="JsonSerializerOptions"/> is expensive to construct and thread-safe once built,
/// so a single static instance avoids repeated allocations on every deserialization call.
/// All instances use <see cref="DataverseColumnResolver"/> so that JSON property names match
/// the names used when building URLs.
/// </summary>
/// <remarks>
/// Each instance is read-only from the start. System.Text.Json caches a type's metadata only on read-only options: on
/// options not yet used to serialize, <see cref="JsonSerializerOptions.GetTypeInfo(Type)"/> resolves the type again on
/// every call, running <see cref="DataverseColumnResolver"/> over each property (#327).
/// </remarks>
internal static class JsonDefaults
{
    private static readonly Snapshot _current = new();

    /// <summary>Reads responses (records, collections, action results).</summary>
    internal static JsonSerializerOptions CaseInsensitive => _current.CaseInsensitive;

    /// <summary>Writes a non-entity object without its null members (action request parameters).</summary>
    internal static JsonSerializerOptions IgnoreNull => _current.IgnoreNull;

    /// <summary>
    /// Writes an entity as a create or update payload: null members omitted, lookups as binds, navigation
    /// properties skipped, column names lowercase unless mapped (see <see cref="DataverseColumnResolver.CreateEntityWrite"/>).
    /// </summary>
    internal static JsonSerializerOptions EntityPayload => _current.EntityPayload;

    /// <summary>Writes individual values and finished JSON payloads.</summary>
    internal static JsonSerializerOptions PayloadSerialization => _current.PayloadSerialization;

    /// <summary>
    /// Writes a record as Dataverse returns it, so <see cref="CaseInsensitive"/> reads it back (see
    /// <see cref="DataverseColumnResolver.CreateResponse"/>). Nulls are written, as Dataverse does.
    /// </summary>
    internal static JsonSerializerOptions Response => _current.Response;

    internal sealed class Snapshot
    {
        public readonly JsonSerializerOptions CaseInsensitive = ReadOnly(new()
        {
            PropertyNameCaseInsensitive = true,
            TypeInfoResolver = DataverseColumnResolver.CreateRead(),
            PropertyNamingPolicy = DataverseColumnResolver.ProvisionalNames
        });

        public readonly JsonSerializerOptions IgnoreNull = ReadOnly(new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            TypeInfoResolver = DataverseColumnResolver.CreateRead(),
            PropertyNamingPolicy = DataverseColumnResolver.ProvisionalNames
        });

        public readonly JsonSerializerOptions EntityPayload = ReadOnly(new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = DataverseColumnResolver.CreateEntityWrite(),
            PropertyNamingPolicy = DataverseColumnResolver.ProvisionalNames
        });

        public readonly JsonSerializerOptions PayloadSerialization = ReadOnly(new()
        {
            WriteIndented = false,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = DataverseColumnResolver.CreateRead(),
            PropertyNamingPolicy = DataverseColumnResolver.ProvisionalNames
        });

        public readonly JsonSerializerOptions Response = ReadOnly(new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = DataverseColumnResolver.CreateResponse(),
            PropertyNamingPolicy = DataverseColumnResolver.ProvisionalNames
        });

        private static JsonSerializerOptions ReadOnly(JsonSerializerOptions options)
        {
            options.MakeReadOnly();
            return options;
        }
    }
}
