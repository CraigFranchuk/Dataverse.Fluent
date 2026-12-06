using System.Buffers;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dataverse.Fluent.Builders.Expressions;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Writes many records of one table with the Dataverse bulk operation messages <c>CreateMultiple</c>,
/// <c>UpdateMultiple</c> and <c>UpsertMultiple</c>, which are much faster than one request per record or a
/// <c>$batch</c>. The records are sent in chunks of <see cref="ChunkSize"/>, optionally in parallel.
/// </summary>
/// <typeparam name="T">The POCO type of the table.</typeparam>
/// <remarks>
/// <para>
/// On a standard table, Dataverse applies each chunk in one transaction: when any record in a chunk fails, none of
/// the chunk is written. Chunks are independent, so earlier chunks stay written. On an elastic table a chunk can
/// partly succeed. Not every standard table supports these messages; Dataverse rejects the request when it does not.
/// </para>
/// <para>
/// Records are serialized as by <see cref="EntityBuilder{T}.SetFrom(T)"/>: <see langword="null"/> properties are left
/// out, lookups are written as <c>@odata.bind</c>, and properties marked <see cref="DataverseReadOnlyAttribute"/> for
/// the operation are removed.
/// </para>
/// <para>
/// This type is not thread-safe. A terminal method (<see cref="CreateAsync"/>, <see cref="UpdateAsync"/>,
/// <see cref="UpsertAsync"/>, <see cref="UpsertByAlternateKeyAsync{TKey}"/>) consumes the builder. Every record is
/// validated and serialized before the first request, so a call with a record that fails either sends nothing and
/// leaves the builder usable: it can be called again with corrected records.
/// </para>
/// </remarks>
public sealed class BulkBuilder<T> where T : class
{
    private const int DefaultChunkSize = 100;

    private readonly IDataverseTransport _transport;
    private readonly string _entitySet;
    private readonly string _odataType;

    private int _chunkSize = DefaultChunkSize;
    private int _maxDegreeOfParallelism = 1;
    private bool _continueOnError;
    private SingleUseGuard _guard;

    internal BulkBuilder(IDataverseTransport transport, string? entitySet, string? entityLogicalName)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));

        if (entitySet != null)
            ArgumentException.ThrowIfNullOrWhiteSpace(entitySet);
        if (entityLogicalName != null)
            ArgumentException.ThrowIfNullOrWhiteSpace(entityLogicalName);

        _entitySet = entitySet ?? ODataPropertyNameCache.GetEntitySetName<T>();
        var logicalName = entityLogicalName
            ?? AttributeNameResolver.ResolveEntityLogicalName(typeof(T))
            ?? typeof(T).Name.ToLowerInvariant();
        _odataType = $"Microsoft.Dynamics.CRM.{logicalName}";
    }

    /// <summary>
    /// Sets the number of records per request. Default: 100. Microsoft suggests 100 to 1,000 for standard tables with
    /// small records and no plug-ins, and 100 for elastic tables. Lower it when requests hit the size or time limits.
    /// </summary>
    /// <param name="size">Records per request, at least 1.</param>
    public BulkBuilder<T> ChunkSize(int size)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        _chunkSize = size;
        return this;
    }

    /// <summary>
    /// Sets how many requests are in flight at once. Default: 1, one chunk after another. Parallel requests raise
    /// throughput; Dataverse's service protection limits allow up to 52 concurrent requests per user, and the
    /// resilience pipeline waits out HTTP 429 responses.
    /// </summary>
    /// <param name="maxDegreeOfParallelism">Concurrent requests, at least 1.</param>
    public BulkBuilder<T> MaxDegreeOfParallelism(int maxDegreeOfParallelism)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDegreeOfParallelism, 1);
        _maxDegreeOfParallelism = maxDegreeOfParallelism;
        return this;
    }

    /// <summary>
    /// Sends the remaining chunks after one fails. By default no new chunk is sent after a failure (chunks already in
    /// flight complete), and the unsent chunks are reported as <see cref="BulkChunkStatus.NotSent"/>.
    /// </summary>
    public BulkBuilder<T> ContinueOnError(bool value = true)
    {
        _continueOnError = value;
        return this;
    }

    /// <summary>
    /// Creates the records with <c>CreateMultiple</c>. The result holds their IDs in the order passed in.
    /// </summary>
    /// <param name="entities">The records to create.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The outcome of each chunk. A failed chunk does not throw; see <see cref="BulkResult.ThrowIfAnyFailed"/>.</returns>
    /// <exception cref="BulkOperationCanceledException"><paramref name="ct"/> was cancelled after the operation
    /// started. Its <see cref="BulkOperationCanceledException.Result"/> holds the chunks already written.</exception>
    public Task<BulkResult> CreateAsync(IEnumerable<T> entities, CancellationToken ct = default)
    {
        _guard.ThrowIfUsed();
        var items = Materialize(entities);
        var chunks = BuildChunks(items, (item, _) => Target(item, DataverseOperation.Create));
        _guard.Use();

        return ExecuteAsync("CreateMultiple", chunks, items.Count, readIds: true, ct);
    }

    /// <summary>
    /// Updates existing records with <c>UpdateMultiple</c>, each identified by its primary key. Only the properties
    /// that are set are sent, as with <see cref="EntityBuilder{T}.SetFrom(T)"/>.
    /// </summary>
    /// <param name="entities">The records to update.</param>
    /// <param name="primaryKey">The primary key property, e.g. <c>a =&gt; a.AccountId</c>. Every record must have a
    /// non-empty value, and the values must be distinct.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The outcome of each chunk. A failed chunk does not throw; see <see cref="BulkResult.ThrowIfAnyFailed"/>.</returns>
    /// <exception cref="ArgumentException">A record has no primary key value, or two records have the same one.
    /// Dataverse would silently apply only the first of them.</exception>
    /// <remarks>The Web API does not support alternate keys with <c>UpdateMultiple</c>; use
    /// <see cref="UpsertByAlternateKeyAsync{TKey}"/> to write by alternate key.</remarks>
    /// <exception cref="BulkOperationCanceledException"><paramref name="ct"/> was cancelled after the operation
    /// started. Its <see cref="BulkOperationCanceledException.Result"/> holds the chunks already written.</exception>
    public Task<BulkResult> UpdateAsync(IEnumerable<T> entities, Expression<Func<T, Guid?>> primaryKey, CancellationToken ct = default)
    {
        _guard.ThrowIfUsed();
        var items = Materialize(entities);
        var (column, ids) = ReadPrimaryKeys(items, primaryKey);
        var chunks = BuildChunks(items, (item, index) =>
        {
            // As for SetFrom on an update: create-only columns (e.g. statecode) never overwrite an existing record.
            var target = Target(item, DataverseOperation.Create, DataverseOperation.Update);
            target[column] = ids[index];
            return target;
        });
        _guard.Use();

        return ExecuteAsync("UpdateMultiple", chunks, items.Count, readIds: false, ct);
    }

    /// <summary>
    /// Creates or updates records with <c>UpsertMultiple</c>, each identified by its primary key: a record that
    /// exists is updated, any other is created with that ID.
    /// </summary>
    /// <param name="entities">The records to write.</param>
    /// <param name="primaryKey">The primary key property, e.g. <c>a =&gt; a.AccountId</c>. Every record must have a
    /// non-empty value, and the values must be distinct.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The outcome of each chunk. Dataverse does not report which records were created.</returns>
    /// <exception cref="ArgumentException">A record has no primary key value, or two records have the same one.</exception>
    /// <exception cref="BulkOperationCanceledException"><paramref name="ct"/> was cancelled after the operation
    /// started. Its <see cref="BulkOperationCanceledException.Result"/> holds the chunks already written.</exception>
    public Task<BulkResult> UpsertAsync(IEnumerable<T> entities, Expression<Func<T, Guid?>> primaryKey, CancellationToken ct = default)
    {
        _guard.ThrowIfUsed();
        var items = Materialize(entities);
        var (column, ids) = ReadPrimaryKeys(items, primaryKey);
        var chunks = BuildChunks(items, (item, index) =>
        {
            var target = Target(item, DataverseOperation.Create, DataverseOperation.Update);
            target[column] = ids[index];
            return target;
        });
        _guard.Use();

        return ExecuteAsync("UpsertMultiple", chunks, items.Count, readIds: false, ct);
    }

    /// <summary>
    /// Creates or updates records with <c>UpsertMultiple</c>, each identified by an alternate key: a record whose key
    /// matches is updated, any other is created.
    /// </summary>
    /// <typeparam name="TKey">The key property type, or an anonymous type for a composite key.</typeparam>
    /// <param name="entities">The records to write.</param>
    /// <param name="alternateKey">The key column, e.g. <c>a =&gt; a.AccountNumber</c>, or the columns of a composite
    /// key, e.g. <c>a =&gt; new { a.Code, a.Region }</c>. Every record must have a value for each, and the keys must be
    /// distinct.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The outcome of each chunk. Dataverse does not report which records were created.</returns>
    /// <exception cref="ArgumentException">A record has a <see langword="null"/> key value, or two records have the
    /// same key. Keys are compared case-insensitively, as Dataverse compares them.</exception>
    /// <exception cref="BulkOperationCanceledException"><paramref name="ct"/> was cancelled after the operation
    /// started. Its <see cref="BulkOperationCanceledException.Result"/> holds the chunks already written.</exception>
    public Task<BulkResult> UpsertByAlternateKeyAsync<TKey>(IEnumerable<T> entities, Expression<Func<T, TKey>> alternateKey, CancellationToken ct = default)
    {
        _guard.ThrowIfUsed();
        ArgumentNullException.ThrowIfNull(alternateKey);
        var items = Materialize(entities);

        var members = MemberPathExtractor.GetMembers(alternateKey);
        var columns = members.ConvertAll(ODataPropertyNameCache.GetODataPropertyName);
        var references = new string[items.Count];

        for (var i = 0; i < items.Count; i++)
        {
            var pairs = new List<KeyValuePair<string, object>>(members.Count);
            for (var m = 0; m < members.Count; m++)
            {
                var value = GetValue(members[m], items[i])
                    ?? throw new ArgumentException($"The record at index {i} has no value for the alternate key column '{columns[m]}'.", nameof(entities));
                pairs.Add(new(columns[m], value));
            }
            // Percent-encoded as in a URL path, although it is written in the JSON body. Checked on 2026-12-02
            // (#163): UpsertMultiple URL-decodes a target's @odata.id, unlike @odata.bind or the @odata.id of an
            // associate. Encoded, a key holding space, & # ? + % ' or non-ASCII text matches and is stored exactly;
            // written as is, 'a%20b' is stored as 'a b' and # or ? are a syntax error. '/' and '\' are rejected in
            // either form, as FormatCompositeKey rejects them. The reference must be relative: an absolute URL is
            // a bad request.
            references[i] = $"{_entitySet}({AlternateKeyFormatter.FormatCompositeKey(pairs)})";
        }

        // Dataverse compares key values with its case-insensitive collation. Checked on 2026-12-02 (#163): two
        // requests whose keys differ only in case write the same record, and in one request they fail it with a
        // duplicate-value error, as two equal keys do.
        EnsureDistinct(references, StringComparer.OrdinalIgnoreCase, "alternate key");
        var chunks = BuildChunks(items, (item, index) =>
        {
            var target = Target(item, DataverseOperation.Create, DataverseOperation.Update);

            // The key goes in @odata.id only. Checked on 2026-12-02 (#163): with the key column also among the
            // target's properties, Dataverse fails the request when the record does not exist yet ("An unexpected
            // error occurred", 0x80040216), and from @odata.id alone it creates the record with its key set.
            foreach (var column in columns)
                target.Remove(column);

            target["@odata.id"] = references[index];
            return target;
        });
        _guard.Use();

        return ExecuteAsync("UpsertMultiple", chunks, items.Count, readIds: false, ct);
    }

    // Serializes one record and marks its table, which every item of Targets must carry.
    private JsonObject Target(T item, params DataverseOperation[] operations)
    {
        var target = EntityPayload.Serialize(item, operations) as JsonObject
            ?? throw new InvalidOperationException($"'{typeof(T).Name}' does not serialize to a JSON object.");
        target.Insert(0, "@odata.type", _odataType);
        return target;
    }

    // Serializes every record before the first request. Serialized chunk by chunk, a record that cannot be written
    // (a lookup that cannot be bound, a getter that throws) failed its own chunk after the chunks before it had been
    // applied (#162).
    //
    // The trees of a chunk's records are written to the chunk's UTF-8 body, {"Targets":[...]}, and dropped: only the
    // bodies are held until their chunk is sent. A tree takes several times the memory of its JSON (#329). The body is
    // written with the options the HTTP transport writes a payload with, so it is the JSON that was sent before.
    //
    // Each record is written to the body as soon as its tree is built, so one tree is held at a time, and a record that
    // cannot be written is named by its index like one that cannot be built (#337).
    private byte[][] BuildChunks(List<T> items, Func<T, int, JsonObject> buildTarget)
    {
        var chunks = new byte[(items.Count + _chunkSize - 1) / _chunkSize][];
        var body = new ArrayBufferWriter<byte>();
        var writerOptions = new JsonWriterOptions { Encoder = JsonDefaults.PayloadSerialization.Encoder };
        for (var chunk = 0; chunk < chunks.Length; chunk++)
        {
            body.ResetWrittenCount();
            using (var writer = new Utf8JsonWriter(body, writerOptions))
            {
                writer.WriteStartObject();
                writer.WriteStartArray("Targets");

                var end = Math.Min(items.Count, (chunk + 1) * _chunkSize);
                for (var i = chunk * _chunkSize; i < end; i++)
                {
                    try
                    {
                        buildTarget(items[i], i).WriteTo(writer, JsonDefaults.PayloadSerialization);
                    }
                    catch (Exception ex)
                    {
                        throw new ArgumentException($"The record at index {i} cannot be serialized: {ex.Message}", ex);
                    }
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            chunks[chunk] = body.WrittenSpan.ToArray();
        }

        return chunks;
    }

    private static List<T> Materialize(IEnumerable<T> entities)
    {
        ArgumentNullException.ThrowIfNull(entities);

        var items = entities.ToList();
        var nullIndex = items.FindIndex(item => item is null);
        if (nullIndex >= 0)
            throw new ArgumentException($"The record at index {nullIndex} is null.", nameof(entities));
        return items;
    }

    private static (string Column, Guid[] Ids) ReadPrimaryKeys(List<T> items, Expression<Func<T, Guid?>> primaryKey)
    {
        ArgumentNullException.ThrowIfNull(primaryKey);

        var property = MemberPathExtractor.GetProperty(primaryKey);
        var column = ODataPropertyNameCache.GetODataPropertyName(property);
        var ids = new Guid[items.Count];

        for (var i = 0; i < items.Count; i++)
        {
            var value = property.GetValue(items[i]) as Guid?;
            if (value is not { } id || id == Guid.Empty)
                throw new ArgumentException($"The record at index {i} has no value for the primary key '{column}'.", nameof(primaryKey));
            ids[i] = id;
        }

        EnsureDistinct(ids.Select(id => id.ToString("D", CultureInfo.InvariantCulture)), StringComparer.Ordinal, "primary key");
        return (column, ids);
    }

    // Duplicates are refused before anything is sent, because Dataverse does not report them reliably. Checked on
    // 2026-12-02 (#163): UpdateMultiple and UpsertMultiple with the same ID twice succeed and merge the two records,
    // the first one's value winning for a column both set; UpsertMultiple with the same alternate key twice fails
    // the whole request with a duplicate-value error when the record does not exist yet.
    private static void EnsureDistinct(IEnumerable<string> keys, StringComparer comparer, string kind)
    {
        var seen = new Dictionary<string, int>(comparer);
        var index = 0;
        foreach (var key in keys)
        {
            if (!seen.TryAdd(key, index))
                throw new ArgumentException($"The records at index {seen[key]} and {index} have the same {kind} ({key}).");
            index++;
        }
    }

    private static object? GetValue(MemberInfo member, T item) => member switch
    {
        PropertyInfo property => property.GetValue(item),
        FieldInfo field => field.GetValue(item),
        _ => throw new ArgumentException($"'{member.Name}' is not a property or field.")
    };

    // Sends the bodies BuildChunks wrote, which hold recordCount records.
    private async Task<BulkResult> ExecuteAsync(
        string message, byte[]?[] chunks, int recordCount, bool readIds, CancellationToken ct)
    {
        var chunkCount = chunks.Length;
        var results = new BulkChunkResult?[chunkCount];
        var url = $"{_entitySet}/Microsoft.Dynamics.CRM.{message}";
        var stop = 0;

        // Set when the token stopped the operation: while waiting to send a chunk, or in a chunk in flight.
        var cancelled = 0;

        using var gate = new SemaphoreSlim(_maxDegreeOfParallelism, _maxDegreeOfParallelism);
        var running = new List<Task>(chunkCount);
        try
        {
            for (var chunk = 0; chunk < chunkCount; chunk++)
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                if (Volatile.Read(ref stop) != 0)
                {
                    gate.Release();
                    break;
                }
                running.Add(SendChunkAsync(chunk));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            cancelled = 1;
        }
        finally
        {
            // Writes in flight are awaited even on cancellation, so the gate is not disposed under them and their
            // outcome is in the result. SendChunkAsync records every failure and does not throw.
            await Task.WhenAll(running).ConfigureAwait(false);
        }

        for (var chunk = 0; chunk < chunkCount; chunk++)
        {
            var (start, count) = Bounds(chunk);
            results[chunk] ??= new BulkChunkResult(start, count, BulkChunkStatus.NotSent, [], null);
        }

        var result = new BulkResult(results!);

        // The chunks already written are not lost with the cancellation: the exception carries them (#157).
        if (cancelled != 0)
            throw new BulkOperationCanceledException(result, ct);

        return result;

        async Task SendChunkAsync(int chunk)
        {
            var (start, count) = Bounds(chunk);
            try
            {
                // The chunk's tree is built only now, from its body, and the array stops holding the body: the records
                // are held as trees only while their chunk is in flight (#329). The tree reads the body as it is, so
                // the request sends the same JSON, property order and number text included.
                var payload = JsonNode.Parse(chunks[chunk]!)!.AsObject();
                chunks[chunk] = null;

                var request = new DataverseRequest(HttpMethod.Post, url) { Payload = payload };
                using var response = await _transport.SendAsync(request, ct).ConfigureAwait(false);

                // Dataverse has applied the chunk, so its IDs are read even when the token is cancelled meanwhile:
                // the response is buffered, and dropping it would lose the records just created (#157).
                IReadOnlyList<Guid> ids = readIds ? await ReadIdsAsync(response, CancellationToken.None).ConfigureAwait(false) : [];

                // Ids[i] is documented as the ID of record StartIndex + i, which only holds with one ID per record.
                if (readIds && ids.Count != count)
                    throw new InvalidOperationException(
                        $"{message} returned {ids.Count} ID(s) for the {count} record(s) at index {start} to {start + count - 1}. " +
                        "The records may have been written, and the IDs cannot be matched to them.");

                results[chunk] = new BulkChunkResult(start, count, BulkChunkStatus.Succeeded, ids, null);
            }
            catch (Exception ex)
            {
                // A chunk cancelled in flight is Failed with the cancellation as its error: Dataverse may or may not
                // have applied it. It stops the operation whatever ContinueOnError says.
                results[chunk] = new BulkChunkResult(start, count, BulkChunkStatus.Failed, [], ex);
                if (ex is OperationCanceledException && ct.IsCancellationRequested)
                {
                    Interlocked.Exchange(ref cancelled, 1);
                    Interlocked.Exchange(ref stop, 1);
                }
                else if (!_continueOnError)
                {
                    Interlocked.Exchange(ref stop, 1);
                }
            }
            finally
            {
                gate.Release();
            }
        }

        (int Start, int Count) Bounds(int chunk)
        {
            var start = chunk * _chunkSize;
            return (start, Math.Min(_chunkSize, recordCount - start));
        }
    }

    private static async Task<IReadOnlyList<Guid>> ReadIdsAsync(DataverseResponse response, CancellationToken ct)
    {
        var json = await response.ReadJsonObjectAsync(ct).ConfigureAwait(false);
        return json["Ids"] is JsonArray ids
            ? [.. ids.Select(id => Guid.Parse(id!.GetValue<string>(), CultureInfo.InvariantCulture))]
            : [];
    }
}
