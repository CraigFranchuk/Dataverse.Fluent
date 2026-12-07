using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Implementation of fluent builder for executing Dataverse functions.
/// Supports both bound and unbound functions with query string parameters.
/// </summary>
/// <typeparam name="TResponse">
/// The type the response is read as. A class is read from the response object; a collection or a single value
/// (<c>List&lt;T&gt;</c>, <c>int</c>, <c>string</c>) is read from its <c>value</c> property, where Dataverse puts one.
/// <c>JsonObject</c>, <c>JsonElement</c> or <c>object</c> give the response as raw JSON.
/// </typeparam>
/// <remarks>
/// This type is not thread-safe. Each instance should be used for a single operation and not shared across threads.
/// <see cref="ExecuteAsync"/> and <see cref="ToRequestAsync"/> mark the builder as consumed; subsequent calls will throw
/// <see cref="InvalidOperationException"/>.
/// </remarks>
public sealed class FunctionBuilder<TResponse>
{
    private readonly IDataverseTransport _client;
    private readonly string _functionName;
    private readonly string? _entitySet;
    private readonly Guid? _entityId;
    private readonly Dictionary<string, object?> _parameters = [];
    private SingleUseGuard _guard;

    internal FunctionBuilder(IDataverseTransport client, string functionName, string? entitySet = null, Guid? entityId = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _functionName = functionName ?? throw new ArgumentNullException(nameof(functionName));
        _entitySet = entitySet;
        _entityId = entityId;
    }

    /// <summary>
    /// Adds a parameter to the function call (appended as query string).
    /// </summary>
    /// <param name="parameterName">The parameter name</param>
    /// <param name="value">The parameter value. A record is passed as a <see cref="DataverseReference"/>, such as
    /// <c>DataverseReference.To&lt;Account&gt;(id)</c> or <c>new DataverseReference("campaign", id)</c>.</param>
    /// <exception cref="ArgumentException"><paramref name="value"/> is a <see cref="DataverseReference"/> read without
    /// its table.</exception>
    public FunctionBuilder<TResponse> WithParameter(string parameterName, object? value)
    {
        if (string.IsNullOrWhiteSpace(parameterName))
            throw new ArgumentNullException(nameof(parameterName));

        _parameters[parameterName] = value is DataverseReference record ? RecordParameters.ThrowIfNoTable(parameterName, record) : value;
        return this;
    }

    /// <summary>
    /// Executes the function and returns the response.
    /// </summary>
    /// <param name="ct">Optional cancellation token</param>
    /// <returns>The response, or <c>default</c> when it has no body or is an empty object.</returns>
    /// <exception cref="JsonException">The response cannot be read as <typeparamref name="TResponse"/>.</exception>
    /// <exception cref="NotSupportedException">A parameter is NaN or an infinity.</exception>
    public async Task<TResponse?> ExecuteAsync(CancellationToken ct = default)
    {
        // Built first: a parameter that cannot be formatted throws without consuming the builder.
        _guard.ThrowIfUsed();
        var request = BuildRequest(await WriteRecordsAsync(ct).ConfigureAwait(false));
        _guard.Use();
        using var response = await RequestSender.SendAsync(_client, request, ct).ConfigureAwait(false);
        return await OperationResponse.ReadAsync<TResponse>(response, _functionName, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds the request <see cref="ExecuteAsync"/> would send, without sending it, so the function can be queued
    /// in a batch with <see cref="BatchBuilder.Add(DataverseRequest)"/>. It is a GET, so it is added at the top
    /// level of the batch. The builder is consumed.
    /// </summary>
    /// <remarks>
    /// A record parameter is written with its table's primary key column, which is read from the environment's
    /// metadata the first time the table is used; that is why this method is asynchronous.
    /// </remarks>
    /// <param name="ct">Optional cancellation token</param>
    /// <exception cref="NotSupportedException">A parameter is NaN or an infinity.</exception>
    /// <exception cref="InvalidOperationException">A record parameter names a table the environment does not have.</exception>
    public async Task<DataverseRequest> ToRequestAsync(CancellationToken ct = default)
    {
        _guard.ThrowIfUsed();
        var request = BuildRequest(await WriteRecordsAsync(ct).ConfigureAwait(false));
        _guard.Use();
        return request;
    }

    private Task<Dictionary<string, JsonObject>> WriteRecordsAsync(CancellationToken ct)
        => RecordParameters.WriteAllAsync(_client,
            _parameters.Where(p => p.Value is DataverseReference).Select(p => KeyValuePair.Create(p.Key, (DataverseReference)p.Value!)), ct);

    // A response read as a record with a polymorphic lookup needs the lookup's table, which Dataverse sends only when
    // asked (see OperationResponse.PreferenceFor).
    private DataverseRequest BuildRequest(Dictionary<string, JsonObject> records)
    {
        var request = new DataverseRequest(HttpMethod.Get, BuildFunctionUrl(records));
        if (OperationResponse.PreferenceFor(typeof(TResponse)) is { } prefer)
            request.Headers["Prefer"] = prefer;
        return request;
    }

    // Parameters are passed as OData parameter aliases: Func(Name=@p1,Amount=@p2)?@p1='a b'&@p2=1.5.
    // Aliases keep the function segment free of literals, so each value is escaped once as a
    // query-string value and complex values can be sent as JSON (e.g. a string array).
    // A record is written as JSON with its type and primary key (see RecordParameters).
    private string BuildFunctionUrl(Dictionary<string, JsonObject> records)
    {
        var baseUrl = _entitySet != null && _entityId.HasValue
            ? $"{_entitySet}({_entityId.Value})/Microsoft.Dynamics.CRM.{_functionName}"
            : _functionName;

        if (_parameters.Count == 0)
        {
            return baseUrl;
        }

        var assignments = new List<string>(_parameters.Count);
        var aliasValues = new List<string>(_parameters.Count);
        var index = 1;
        foreach (var (name, value) in _parameters)
        {
            var alias = $"@p{index++}";
            assignments.Add($"{name}={alias}");
            var literal = value is DataverseReference ? records[name].ToJsonString() : FormatLiteral(value);
            aliasValues.Add($"{alias}={Uri.EscapeDataString(literal)}");
        }

        return $"{baseUrl}({string.Join(",", assignments)})?{string.Join("&", aliasValues)}";
    }

    // Formats a parameter value as an OData literal (before URL encoding). Checked against Dataverse on 2026-11-18:
    // GUIDs and dates must be unquoted ("Edm.String cannot be converted to Edm.Guid"), and an enum must be the
    // qualified member, Microsoft.Dynamics.CRM.Type'Member' ("Edm.Int32 cannot be converted to ...").
    // Checked on 2026-12-02 (#164): text must be in single quotes; the JSON form "a" is a syntax error, which is how a
    // char was written. A time of day and a collection of enums are written as OData defines them and have not been
    // checked: no function that takes one was found.
    internal static string FormatLiteral(object? value) => ODataLiteral.ThrowIfNotFinite(value) switch
    {
        null => "null",
        string s => ODataLiteral.Quote(s),
        char or TimeOnly => ODataLiteral.Format(value),
        Guid g => g.ToString(),
        bool b => b ? "true" : "false",
        // Converted to UTC before the 'Z' is appended (see ODataLiteral).
        DateTime dt => ODataLiteral.FormatDateTime(dt),
        DateTimeOffset dto => ODataLiteral.FormatDateTime(dto),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        Enum e => FormatEnum(e),
        sbyte or byte or short or ushort or int or uint or long or ulong or decimal or double or float
            => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        // In JSON an enum is its member name; the qualified form above is the URL literal of a single enum.
        System.Collections.IEnumerable items when OperationParameters.IsEnumParameter(value)
            => OperationParameters.EnumMemberNamesArray(items).ToJsonString(),
        var other => JsonSerializer.Serialize(other, other.GetType(), JsonDefaults.PayloadSerialization)
    };

    // Microsoft.Dynamics.CRM.EntityFilters'Entity,Attributes': the C# enum's type and member names must match the
    // Dataverse enum's, as the library has no metadata to map them.
    private static string FormatEnum(Enum value)
        => $"Microsoft.Dynamics.CRM.{value.GetType().Name}'{EnumMemberNames.Format(value).Replace(", ", ",", StringComparison.Ordinal)}'";
}
