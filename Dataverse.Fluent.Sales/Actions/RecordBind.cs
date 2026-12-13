using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Sales.Actions;

/// <summary>
/// Writes the bind of a close record, <c>"/incidents(id)"</c> for a record that exists, or <c>"$1"</c> for one an earlier
/// operation of the same batch changeset creates (checked 2026-12-10, CloseIncident). The public properties are the
/// record's ID and a <see cref="BatchReference"/>, so no OData is written by hand (#196, #376).
/// </summary>
internal static class RecordBind
{
    /// <exception cref="InvalidOperationException">Both or neither of the ID and the reference is set.</exception>
    public static string Write(string entitySet, Guid id, BatchReference? reference, string idProperty, string referenceProperty)
    {
        if (reference is { } created)
        {
            return id == Guid.Empty
                ? created.Token
                : throw new InvalidOperationException(
                    $"Both {idProperty} and {referenceProperty} are set. Name the record once: by its ID when it exists, " +
                    "or by the reference of the operation that creates it.");
        }

        return id == Guid.Empty
            ? throw new InvalidOperationException($"The record is not named: set {idProperty}, or {referenceProperty} for a record an earlier operation of the batch creates.")
            : $"/{entitySet}({id})";
    }
}
