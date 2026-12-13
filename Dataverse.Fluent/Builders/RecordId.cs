using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Builders;

/// <summary>Checks a record ID that addresses a record in a request URL.</summary>
internal static class RecordId
{
    /// <summary>
    /// Throws when <paramref name="id"/> is <see cref="Guid.Empty"/>: it is what an ID that was never set looks like,
    /// and Dataverse only rejects a request for <c>{set}(00000000-0000-0000-0000-000000000000)</c> after a round
    /// trip, with an error that does not point at the caller's missing ID.
    /// </summary>
    /// <exception cref="EmptyRecordIdException"><paramref name="id"/> is <see cref="Guid.Empty"/>.</exception>
    public static Guid ThrowIfEmpty(Guid id, string paramName)
    {
        if (id == Guid.Empty)
        {
            throw new EmptyRecordIdException(
                "The record ID is Guid.Empty, which addresses no record. Pass the record's ID, or leave the ID out to create a record.",
                paramName,
                lookup: null);
        }

        return id;
    }

    /// <summary>Throws when the ID of the record a lookup is bound to is <see cref="Guid.Empty"/>: it names no record.</summary>
    /// <param name="id">The ID of the record to bind.</param>
    /// <param name="paramName">The name of the parameter that held the ID.</param>
    /// <param name="lookup">The lookup being bound: its property name, or its lookup field.</param>
    /// <param name="clearWith">How to clear the lookup instead, for the message.</param>
    /// <exception cref="EmptyRecordIdException"><paramref name="id"/> is <see cref="Guid.Empty"/>.</exception>
    public static Guid ThrowIfEmptyLookupTarget(Guid id, string paramName, string lookup, string clearWith)
    {
        if (id == Guid.Empty)
        {
            throw new EmptyRecordIdException(
                $"The ID for lookup '{lookup}' is Guid.Empty, which addresses no record. Pass the ID of the record to bind, or clear the lookup with {clearWith}.",
                paramName,
                lookup);
        }

        return id;
    }
}
