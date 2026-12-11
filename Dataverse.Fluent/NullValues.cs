namespace Dataverse.Fluent;

/// <summary>What <c>SetFrom</c> does with a property of the model that is <see langword="null"/>.</summary>
public enum NullValues
{
    /// <summary>
    /// A null property is left out of the payload: "not specified", so the column is not changed. The default of
    /// every <c>SetFrom</c> overload: a partial model never clears a column it did not mean to.
    /// </summary>
    Omit = 0,

    /// <summary>
    /// A null column is written as <c>"column": null</c>, which clears it, and a null or <see cref="Guid.Empty"/>
    /// <see cref="DataverseLookupAttribute"/> property as a null bind (<c>"navigation@odata.bind": null</c>), which
    /// clears the lookup. For a write whose model holds the whole record.
    /// </summary>
    Send
}
