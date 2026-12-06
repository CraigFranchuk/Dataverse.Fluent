using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// Tests for the shared <see cref="System.Text.Json.JsonSerializerOptions"/> of <see cref="JsonDefaults"/>.
/// </summary>
public class JsonDefaultsTests
{
    [Fact]
    public void EveryOptionsInstance_IsReadOnlyWhenCreated()
    {
        // System.Text.Json caches a type's metadata only on read-only options. Options were locked only by their first
        // serialization, and until then GetTypeInfo resolved the type again on every call: every Set(x => ...) rebuilt
        // the record type's metadata, about 40 times slower than a cached lookup (#327). New options, not the shared
        // ones, so that what other tests have serialized cannot lock them first.
        var options = new JsonDefaults.Snapshot();

        Assert.All(
            [options.CaseInsensitive, options.IgnoreNull, options.EntityPayload, options.PayloadSerialization, options.Response],
            o => Assert.True(o.IsReadOnly));
    }

    [Fact]
    public void GetTypeInfo_ReturnsTheSameMetadataEachTime()
    {
        var first = JsonDefaults.EntityPayload.GetTypeInfo(typeof(NeverSerialized));
        var second = JsonDefaults.EntityPayload.GetTypeInfo(typeof(NeverSerialized));

        Assert.Same(first, second);
    }

    [EntitySet("neverserialized")]
    private sealed class NeverSerialized
    {
        public string? Name { get; set; }
    }
}
