namespace Dataverse.Fluent.Models;

/// <summary>
/// Thrown when a write is given <see cref="Guid.Empty"/> as a record's ID, or as the record a lookup binds to. An empty
/// ID addresses no record: it is what an ID that was never set looks like, so it is bad data rather than a mistake in
/// the calling code, and a caller that expects it (a source row with no customer) can catch it on its own while a
/// coding error still escapes.
/// </summary>
/// <remarks>
/// It is an <see cref="ArgumentException"/>, so code that catches that keeps working. The call throws before
/// anything is sent, and leaves the builder unchanged. <see cref="ArgumentException.ParamName"/> still names the
/// parameter that held the ID.
/// </remarks>
/// <example>
/// <code>
/// try
/// {
///     batch.Add(client.Entity&lt;Case&gt;().SetLookup(x =&gt; x.Customer, row.CustomerId).ToCreateRequest(), out var created);
/// }
/// catch (EmptyRecordIdException ex)
/// {
///     failures.Add($"{ex.Lookup}: {ex.Message}");
/// }
/// </code>
/// </example>
public class EmptyRecordIdException : ArgumentException
{
    internal EmptyRecordIdException(string message, string? paramName, string? lookup)
        : base(message, paramName)
    {
        Lookup = lookup;
    }

    /// <summary>
    /// The lookup that was given the empty ID: the property name for a call that takes a property expression, the
    /// lookup field for a call that takes a name. <see langword="null"/> when the ID was a record's own ID, or the ID
    /// of a <see cref="DataverseReference"/>.
    /// </summary>
    public string? Lookup { get; }
}
