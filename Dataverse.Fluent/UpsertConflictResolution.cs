namespace Dataverse.Fluent;

/// <summary>
/// What an upsert (<c>PATCH</c> to a record's ID or alternate key) does when the record already exists. It decides the
/// conditional header the request is sent with.
/// </summary>
/// <remarks>
/// An update that must not create a record is <see cref="Builders.EntityWriteBuilder{T}.UpdateAsync"/>, which sends
/// <c>If-Match: *</c>, or <c>If-Match</c> with the ETag given to
/// <see cref="Builders.EntityWriteBuilder{T}.WithETag(string)"/> for optimistic concurrency.
/// </remarks>
public enum UpsertConflictResolution
{
    /// <summary>
    /// Creates the record if it does not exist and updates it if it does. No conditional header is sent.
    /// </summary>
    Upsert,

    /// <summary>
    /// Creates the record only if it does not exist. Sends <c>If-None-Match: *</c>; Dataverse answers
    /// 412 Precondition Failed, and changes nothing, when the record exists.
    /// </summary>
    PreventUpdate
}
