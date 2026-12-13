namespace Dataverse.Fluent.Models;

/// <summary>
/// Dataverse error codes the client tells apart, for a caller that needs a narrower test than
/// <see cref="DataverseException.IsRecordNotFound"/>. For the others see the
/// <see href="https://learn.microsoft.com/en-us/power-apps/developer/data-platform/reference/web-service-error-codes">Web API error codes</see>.
/// </summary>
public static class DataverseErrorCodes
{
    /// <summary>
    /// <c>0x80040217</c>: a 404 for a record addressed by its ID that does not exist ("account With Id = ... Does Not
    /// Exist"). Checked 2026-12-02 for a retrieve and for a DELETE inside a batch, and 2026-12-06 for a direct DELETE.
    /// </summary>
    public const string RecordDoesNotExist = "0x80040217";

    /// <summary>
    /// <c>0x80060891</c>: a 404 for an alternate key that matches no record ("A record with the specified key values
    /// does not exist in account entity"). Checked 2026-12-06 for a DELETE by alternate key, and 2026-12-10 for an upsert
    /// whose body carried the key column as null.
    /// </summary>
    public const string KeyMatchesNoRecord = "0x80060891";
}
