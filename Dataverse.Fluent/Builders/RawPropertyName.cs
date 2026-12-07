using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Reads the name of a property of a parsed <see cref="JsonDocument"/> as UTF-8, so that the names of a page of records
/// can be matched without a string for each (#328).
/// </summary>
internal static class RawPropertyName
{
    /// <summary>
    /// The name of <paramref name="property"/> in UTF-8: the document's own bytes, or the decoded name when it is written
    /// with escape sequences (such as <c>\u0040</c> for <c>@</c>), which Dataverse does not send.
    /// </summary>
    public static ReadOnlySpan<byte> Of(JsonProperty property)
    {
        var raw = JsonMarshal.GetRawUtf8PropertyName(property);
        return raw.Contains((byte)'\\') ? Encoding.UTF8.GetBytes(property.Name) : raw;
    }
}
