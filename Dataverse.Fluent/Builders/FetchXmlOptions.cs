namespace Dataverse.Fluent.Builders;

/// <summary>
/// Options for FetchXML execution.
/// </summary>
public class FetchXmlOptions
{
    /// <summary>
    /// Whether to use no-lock hint to avoid read locks on records.
    /// </summary>
    public bool NoLock { get; set; }

    /// <summary>
    /// Whether to include formatted values in the response.
    /// </summary>
    public bool IncludeFormattedValues { get; set; }

    /// <summary>
    /// Maximum page size for pagination (default: 5000, max allowed by Dataverse).
    /// </summary>
    public int MaxPageSize { get; set; } = 5000;

    /// <summary>
    /// The entity set the query is sent to, such as <c>"new_messages"</c>, in place of the one the result type is
    /// mapped to. It lets one row type read several tables, and a row type without a table mapping (an aggregate or
    /// ID-only row) be used at all. It must be the entity set of the FetchXML's <c>&lt;entity name&gt;</c>: the client
    /// does not derive one from the other. <see langword="null"/>, the default, uses the result type's entity set.
    /// </summary>
    /// <exception cref="ArgumentException">The value is empty or white space.</exception>
    public string? EntitySet
    {
        get;
        set
        {
            if (value is not null)
                ArgumentException.ThrowIfNullOrWhiteSpace(value);
            field = value;
        }
    }

    /// <summary>
    /// Creates default options.
    /// </summary>
    public static FetchXmlOptions Default => new();
}
