using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// A <see cref="DateOnly"/> maps a date-only behaviour column, which Dataverse returns as a bare date. Any other date
/// column holds a date and time, whose date depends on a time zone: reading one fails with an error naming the
/// property, unless the property's own <c>[JsonConverter]</c> chooses the date (issue #32).
/// </summary>
public class DateOnlyReadTests
{
    [DataverseEntity("contact", "contacts")]
    public class Contact
    {
        public DateOnly? BirthDate { get; set; }

        public DateOnly Anniversary { get; set; }
    }

    // Takes the UTC date of a date and time: a conversion the model chooses explicitly.
    private sealed class UtcDate : JsonConverter<DateOnly?>
    {
        public override DateOnly? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.TokenType == JsonTokenType.Null ? null : DateOnly.FromDateTime(reader.GetDateTimeOffset().UtcDateTime);

        public override void Write(Utf8JsonWriter writer, DateOnly? value, JsonSerializerOptions options)
            => writer.WriteStringValue(value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    [DataverseEntity("task", "tasks")]
    public class Task
    {
        [JsonConverter(typeof(UtcDate))]
        public DateOnly? ActualStart { get; set; }
    }

    // Not mapped to a table: an action or function response.
    public class ActionResponse
    {
        public DateOnly? Day { get; set; }
    }

    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonDefaults.CaseInsensitive)!;

    [Fact]
    public void ABareDate_IsRead()
    {
        var contact = Read<Contact>("""{ "birthdate": "2026-12-01", "anniversary": "2020-06-15" }""");

        Assert.Equal(new DateOnly(2026, 12, 1), contact.BirthDate);
        Assert.Equal(new DateOnly(2020, 6, 15), contact.Anniversary);
        Assert.Null(Read<Contact>("""{ "birthdate": null }""").BirthDate);
    }

    [Theory]
    [InlineData("birthdate", "BirthDate")]
    [InlineData("anniversary", "Anniversary")]
    public void ADateAndTime_FailsNamingThePropertyAndColumn(string column, string property)
    {
        var ex = Assert.Throws<JsonException>(() => Read<Contact>($$"""{ "{{column}}": "2026-11-30T14:00:00Z" }"""));

        Assert.Equal(
            $"Contact.{property} is DateOnly, but Dataverse returned '2026-11-30T14:00:00Z' for '{column}', a date and time: the column " +
            "does not have the date-only behaviour. Its date depends on a time zone, so map it as DateTime?, or give the property a " +
            "[JsonConverter] that chooses the date.",
            ex.Message);
    }

    [Fact]
    public void SomethingThatIsNotADate_Fails()
    {
        var ex = Assert.Throws<JsonException>(() => Read<Contact>("""{ "birthdate": "soon" }"""));

        Assert.Equal("Contact.BirthDate is DateOnly, but 'birthdate' is not a date in the form yyyy-MM-dd.", ex.Message);
    }

    [Fact]
    public void ANullForANonNullableDateOnly_StillNamesTheProperty()
    {
        var ex = Assert.Throws<JsonException>(() => Read<Contact>("""{ "anniversary": null }"""));

        Assert.StartsWith("Contact.Anniversary is DateOnly, but Dataverse returned null for 'anniversary'", ex.Message);
    }

    [Fact]
    public void APropertysOwnConverter_ChoosesTheDate()
        => Assert.Equal(new DateOnly(2026, 11, 30), Read<Task>("""{ "actualstart": "2026-11-30T14:00:00Z" }""").ActualStart);

    [Fact]
    public void ADateOnly_IsStillWrittenAsABareDate()
    {
        var contact = new Contact { BirthDate = new DateOnly(2026, 12, 1), Anniversary = new DateOnly(2020, 6, 15) };

        var payload = new DataverseClient(new NullTransport()).Entity<Contact>().SetFrom(contact).ToCreateRequest().Payload!;
        var response = JsonSerializer.Serialize(contact, JsonDefaults.Response);

        Assert.Equal("{\"birthdate\":\"2026-12-01\",\"anniversary\":\"2020-06-15\"}", payload.ToJsonString());
        Assert.Equal("{\"birthdate\":\"2026-12-01\",\"anniversary\":\"2020-06-15\"}", response);
    }

    [Fact]
    public void ATypeNotMappedToATable_KeepsSystemTextJsonsError()
    {
        var ex = Assert.Throws<JsonException>(() => Read<ActionResponse>("""{ "Day": "2026-11-30T14:00:00Z" }"""));

        Assert.DoesNotContain("DateTime?", ex.Message, StringComparison.Ordinal);
    }

    private sealed class NullTransport : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";

        public System.Threading.Tasks.Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
            => System.Threading.Tasks.Task.FromResult(DataverseResponse.Empty());
    }
}
