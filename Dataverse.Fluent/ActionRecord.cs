using System.Text.Json.Nodes;

namespace Dataverse.Fluent;

/// <summary>
/// Builds the value of an action or function parameter that is a record, such as the target of <c>CalculatePrice</c>
/// or the customer of the opportunity <c>QualifyLead</c> creates.
/// </summary>
/// <remarks>
/// The record is written as its type and primary key, <c>{"@odata.type":"Microsoft.Dynamics.CRM.account","accountid":"..."}</c>,
/// which Dataverse reads for an entity parameter (checked on 2026-12-02, #164). A <see cref="DataverseReference"/> cannot
/// be passed as a parameter itself, because Dataverse does not read its shape.
/// </remarks>
/// <example>
/// <code>
/// await client.Action("CalculatePrice")
///     .WithParameter("Target", ActionRecord.Reference("quote", quoteId))
///     .ExecuteAsync();
/// </code>
/// </example>
public static class ActionRecord
{
    /// <summary>
    /// A reference to an existing record, for a parameter that takes a record: its type and its primary key.
    /// </summary>
    /// <param name="logicalName">The table's logical name, such as <c>account</c>. It is lower-cased, as Dataverse
    /// expects.</param>
    /// <param name="id">The record's ID.</param>
    /// <exception cref="ArgumentException"><paramref name="logicalName"/> is empty, or <paramref name="id"/> is
    /// <see cref="Guid.Empty"/>.</exception>
    /// <remarks>The primary key is taken to be <c>{logicalName}id</c>, as it is for every table but the activities.</remarks>
    public static JsonObject Reference(string logicalName, Guid id) => From(new DataverseReference(logicalName, id));

    /// <summary>
    /// A reference to an existing record of the table <typeparamref name="T"/> maps, for a parameter that takes a record.
    /// </summary>
    /// <typeparam name="T">A model mapped with <c>[DataverseEntity]</c>, such as <c>Account</c>.</typeparam>
    /// <param name="id">The record's ID.</param>
    /// <exception cref="ArgumentException"><paramref name="id"/> is <see cref="Guid.Empty"/>.</exception>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> has no logical name mapping.</exception>
    public static JsonObject Reference<T>(Guid id) => From(DataverseReference.To<T>(id));

    // Until #185 the name was used as given, so "Account" produced "Microsoft.Dynamics.CRM.Account" and "Accountid",
    // which Dataverse cannot read, and an empty ID was accepted.
    private static JsonObject From(DataverseReference reference) => new()
    {
        ["@odata.type"] = "Microsoft.Dynamics.CRM." + reference.LogicalName,
        [reference.LogicalName + "id"] = reference.Id
    };
}
