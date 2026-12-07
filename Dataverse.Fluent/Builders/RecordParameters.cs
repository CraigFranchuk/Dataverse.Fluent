using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Writes a <see cref="DataverseReference"/> passed to an action or function as the record Dataverse reads:
/// <c>{"@odata.type":"Microsoft.Dynamics.CRM.account","accountid":"..."}</c>.
/// </summary>
/// <remarks>
/// <para>
/// The record is named by its primary key column, not by <c>{"@odata.id":"accounts(id)"}</c>: checked on 2026-12-03
/// (#196), QualifyLead accepts its <c>SourceCampaignId</c> in that form and ignores it, while <c>campaignid</c> sets
/// the campaign. The key is not always <c>&lt;logicalname&gt;id</c> (a task's is <c>activityid</c>, a process
/// flow's <c>businessprocessflowinstanceid</c>), and a mapping does not record it, so it is read once per table and
/// environment from the table's metadata, <c>EntityDefinitions(LogicalName='x')</c>, which every user can read.
/// </para>
/// </remarks>
internal static class RecordParameters
{
    private static readonly ConcurrentDictionary<(string BaseUrl, string LogicalName), string> PrimaryKeys = new();

    /// <summary>The record parameter Dataverse reads for <paramref name="record"/>, reading its table's key if needed.</summary>
    /// <exception cref="InvalidOperationException">The environment has no table named as the record's.</exception>
    public static async Task<JsonObject> WriteAsync(IDataverseTransport transport, string parameterName, DataverseReference record, CancellationToken ct)
    {
        var logicalName = record.LogicalName!;
        if (!PrimaryKeys.TryGetValue((transport.BaseUrl, logicalName), out var key))
        {
            key = await ReadPrimaryKeyAsync(transport, parameterName, logicalName, ct).ConfigureAwait(false);
            PrimaryKeys[(transport.BaseUrl, logicalName)] = key;
        }

        return new JsonObject { ["@odata.type"] = $"Microsoft.Dynamics.CRM.{logicalName}", [key] = record.Id };
    }

    /// <summary>Each parameter that is a record, written as Dataverse reads it.</summary>
    public static async Task<Dictionary<string, JsonObject>> WriteAllAsync(
        IDataverseTransport transport, IEnumerable<KeyValuePair<string, DataverseReference>> records, CancellationToken ct)
    {
        var written = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (name, record) in records)
            written[name] = await WriteAsync(transport, name, record, ct).ConfigureAwait(false);
        return written;
    }

    private static async Task<string> ReadPrimaryKeyAsync(IDataverseTransport transport, string parameterName, string logicalName, CancellationToken ct)
    {
        var url = $"EntityDefinitions(LogicalName={Uri.EscapeDataString(ODataLiteral.Quote(logicalName))})?$select=PrimaryIdAttribute";
        try
        {
            using var response = await transport.SendAsync(new DataverseRequest(HttpMethod.Get, url), ct).ConfigureAwait(false);
            var body = await response.ReadJsonObjectAsync(ct).ConfigureAwait(false);
            return (string?)body["PrimaryIdAttribute"]
                ?? throw new InvalidOperationException($"The metadata of the table '{logicalName}' has no primary key column.");
        }
        catch (DataverseException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // "EntityMetadata With Id = LogicalName='x' does not exist." (0x80060888)
            throw new InvalidOperationException(
                $"The parameter '{parameterName}' names a record of the table '{logicalName}', which the environment does not have.", ex);
        }
    }

    /// <summary>Checks that <paramref name="record"/>, passed as a parameter, names its table.</summary>
    /// <exception cref="ArgumentException">The reference was read without its table.</exception>
    public static DataverseReference ThrowIfNoTable(string parameterName, DataverseReference record)
        => record.LogicalName is null
            ? throw new ArgumentException(
                $"The record passed as the parameter '{parameterName}' has no table: it was read without the " +
                "Microsoft.Dynamics.CRM.lookuplogicalname annotation. Name the table with new DataverseReference(logicalName, id).",
                nameof(record))
            : record;
}
