using System.Globalization;

namespace Dataverse.Fluent;

/// <summary>
/// Optional Dataverse behaviours sent as request headers: bypassing custom business logic and Power Automate flows,
/// impersonating another user, duplicate detection and solution association. Apply them to every request a client
/// sends with <see cref="IDataverseClient.WithOptions(Action{DataverseRequestOptions})"/>.
/// </summary>
/// <remarks>
/// <para>
/// On a client that already has options, the <c>WithOptions(o => ...)</c> delegate receives a copy of them, so it can
/// add to them, change them or turn them off: <c>o.CallerObjectId = null</c> stops impersonating, and
/// <c>o.BypassPowerAutomateFlows = false</c> lets flows run again.
/// </para>
/// <para>
/// The <c>tag</c> and <c>partitionid</c> optional parameters are query string options, not headers, so they are not
/// covered here.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// // A data load that skips custom plug-ins, workflows and flows.
/// var loader = client.WithOptions(o =>
/// {
///     o.BypassBusinessLogic = BusinessLogicBypass.CustomSync | BusinessLogicBypass.CustomAsync;
///     o.BypassPowerAutomateFlows = true;
/// });
///
/// // Act on behalf of another user.
/// var asUser = client.WithOptions(o => o.CallerObjectId = userObjectId);
/// </code>
/// </example>
public sealed class DataverseRequestOptions
{
    internal const string BypassBusinessLogicHeader = "MSCRM.BypassBusinessLogicExecution";
    internal const string BypassStepIdsHeader = "MSCRM.BypassBusinessLogicExecutionStepIds";
    internal const string BypassFlowsHeader = "MSCRM.SuppressCallbackRegistrationExpanderJob";
    internal const string SuppressDuplicateDetectionHeader = "MSCRM.SuppressDuplicateDetection";
    internal const string SolutionUniqueNameHeader = "MSCRM.SolutionUniqueName";
    internal const string CallerObjectIdHeader = "CallerObjectId";
    internal const string CallerSystemUserIdHeader = "MSCRMCallerID";

    /// <summary>Whether <paramref name="name"/> is one of the two impersonation headers.</summary>
    internal static bool IsImpersonation(string name)
        => name.Equals(CallerObjectIdHeader, StringComparison.OrdinalIgnoreCase)
           || name.Equals(CallerSystemUserIdHeader, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The custom business logic to bypass (<c>MSCRM.BypassBusinessLogicExecution</c>): synchronous plug-ins and
    /// workflows, asynchronous ones, or both. Logic in solutions published by Microsoft still runs, and so do Power
    /// Automate flows (see <see cref="BypassPowerAutomateFlows"/>). The calling user needs the
    /// <c>prvBypassCustomBusinessLogic</c> privilege.
    /// </summary>
    public BusinessLogicBypass BypassBusinessLogic { get; set; }

    /// <summary>
    /// The IDs of specific plug-in step registrations to bypass (<c>MSCRM.BypassBusinessLogicExecutionStepIds</c>),
    /// instead of all custom logic. Dataverse accepts three steps by default. The calling user needs the
    /// <c>prvBypassCustomBusinessLogic</c> privilege.
    /// </summary>
    public IList<Guid> BypassPluginStepIds { get; } = [];

    /// <summary>
    /// Whether to skip triggering Power Automate flows (<c>MSCRM.SuppressCallbackRegistrationExpanderJob</c>).
    /// Flow owners are not notified that their flows did not run.
    /// </summary>
    public bool BypassPowerAutomateFlows { get; set; }

    /// <summary>
    /// Whether a create or update that matches a published duplicate detection rule fails with HTTP 412
    /// (<c>MSCRM.SuppressDuplicateDetection: false</c>). The Web API does not detect duplicates by default.
    /// </summary>
    public bool DetectDuplicates { get; set; }

    /// <summary>
    /// The unique name of an unmanaged solution to add created or updated solution components to
    /// (<c>MSCRM.SolutionUniqueName</c>).
    /// </summary>
    public string? SolutionUniqueName { get; set; }

    /// <summary>
    /// Impersonates the user with this Microsoft Entra object ID (<c>CallerObjectId</c>), the preferred way to
    /// impersonate. The calling user needs the <c>prvActOnBehalfOfAnotherUser</c> privilege. Setting it clears
    /// <see cref="CallerSystemUserId"/>, since a request acts for one user; set it to <see langword="null"/> to stop
    /// impersonating.
    /// </summary>
    public Guid? CallerObjectId
    {
        get => _callerObjectId;
        set
        {
            _callerObjectId = value;
            if (value != null)
                _callerSystemUserId = null;
        }
    }

    /// <summary>
    /// Impersonates the user with this <c>systemuserid</c> (<c>MSCRMCallerID</c>, the legacy header). Setting it
    /// clears <see cref="CallerObjectId"/>, since a request acts for one user; set it to <see langword="null"/> to stop
    /// impersonating.
    /// </summary>
    public Guid? CallerSystemUserId
    {
        get => _callerSystemUserId;
        set
        {
            _callerSystemUserId = value;
            if (value != null)
                _callerObjectId = null;
        }
    }

    private Guid? _callerObjectId;
    private Guid? _callerSystemUserId;

    /// <summary>
    /// Other headers to send with every request, such as one Dataverse adds after this release. Names are
    /// case-insensitive, and values must be printable ASCII. Rejected when <c>WithOptions</c> is called: a header that
    /// a property of these options sends, whether or not the property is set, and one the client sets for each request itself (<c>Authorization</c>,
    /// <c>Accept</c>, <c>If-Match</c>, <c>If-None-Match</c>, <c>Content-ID</c>, a content header such as
    /// <c>Content-Type</c>, or a connection header such as <c>Host</c>).
    /// </summary>
    public IDictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A copy that shares nothing with these options, so that changing either leaves the other as it was.
    /// </summary>
    internal DataverseRequestOptions Clone()
    {
        var copy = new DataverseRequestOptions
        {
            BypassBusinessLogic = BypassBusinessLogic,
            BypassPowerAutomateFlows = BypassPowerAutomateFlows,
            DetectDuplicates = DetectDuplicates,
            SolutionUniqueName = SolutionUniqueName,
            _callerObjectId = _callerObjectId,
            _callerSystemUserId = _callerSystemUserId
        };

        foreach (var id in BypassPluginStepIds)
            copy.BypassPluginStepIds.Add(id);
        foreach (var (name, value) in Headers)
            copy.Headers[name] = value;

        return copy;
    }

    /// <summary>
    /// Validates the options and returns the headers they send. The result is a snapshot: changing the options
    /// afterwards does not change it.
    /// </summary>
    /// <exception cref="ArgumentException">The options are invalid or contradictory.</exception>
    internal Dictionary<string, string> BuildHeaders()
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (BypassBusinessLogic != BusinessLogicBypass.None)
            headers[BypassBusinessLogicHeader] = FormatBypass(BypassBusinessLogic);

        if (BypassPluginStepIds.Count > 0)
        {
            if (BypassPluginStepIds.Contains(Guid.Empty))
                throw new ArgumentException($"{nameof(BypassPluginStepIds)} contains an empty GUID.");
            headers[BypassStepIdsHeader] = string.Join(",", BypassPluginStepIds.Distinct().Select(FormatGuid));
        }

        if (BypassPowerAutomateFlows)
            headers[BypassFlowsHeader] = "true";

        if (DetectDuplicates)
            headers[SuppressDuplicateDetectionHeader] = "false";

        if (SolutionUniqueName != null)
        {
            if (string.IsNullOrWhiteSpace(SolutionUniqueName))
                throw new ArgumentException($"{nameof(SolutionUniqueName)} must not be empty.");
            headers[SolutionUniqueNameHeader] = ValidateValue(SolutionUniqueNameHeader, SolutionUniqueName);
        }

        // At most one is set: setting either clears the other.
        if (CallerObjectId is { } objectId)
            headers[CallerObjectIdHeader] = FormatCaller(objectId, nameof(CallerObjectId));
        if (CallerSystemUserId is { } systemUserId)
            headers[CallerSystemUserIdHeader] = FormatCaller(systemUserId, nameof(CallerSystemUserId));

        foreach (var (name, value) in Headers)
        {
            ValidateName(name);
            ThrowIfSetPerRequest(name);

            // Rejected whether or not the property is set: the property validates the value, and the impersonation
            // properties are alternatives, which a raw header would let a request carry both of.
            if (PropertyOf.TryGetValue(name, out var property))
                throw new ArgumentException($"The '{name}' header is set by the {property} property of {nameof(DataverseRequestOptions)}; set it there, not in {nameof(Headers)}.");
            headers[name] = ValidateValue(name, value);
        }

        return headers;
    }

    // The header each property sends, and so may not be set in Headers.
    private static readonly Dictionary<string, string> PropertyOf = new(StringComparer.OrdinalIgnoreCase)
    {
        [BypassBusinessLogicHeader] = nameof(BypassBusinessLogic),
        [BypassStepIdsHeader] = nameof(BypassPluginStepIds),
        [BypassFlowsHeader] = nameof(BypassPowerAutomateFlows),
        [SuppressDuplicateDetectionHeader] = nameof(DetectDuplicates),
        [SolutionUniqueNameHeader] = nameof(SolutionUniqueName),
        [CallerObjectIdHeader] = nameof(CallerObjectId),
        [CallerSystemUserIdHeader] = nameof(CallerSystemUserId)
    };

    private static string FormatBypass(BusinessLogicBypass bypass)
    {
        const BusinessLogicBypass known = BusinessLogicBypass.CustomSync | BusinessLogicBypass.CustomAsync;
        if ((bypass & ~known) != 0)
        {
            // Like the other option checks, the message names the property; there is no parameter of the caller's to name.
            throw new ArgumentException(
                $"{nameof(BypassBusinessLogic)} has an unknown value: {(int)bypass}. Use {nameof(BusinessLogicBypass.CustomSync)}, " +
                $"{nameof(BusinessLogicBypass.CustomAsync)}, or both.");
        }

        return bypass switch
        {
            BusinessLogicBypass.CustomSync => "CustomSync",
            BusinessLogicBypass.CustomAsync => "CustomAsync",
            _ => "CustomSync,CustomAsync"
        };
    }

    private static string FormatCaller(Guid id, string property)
        => id == Guid.Empty
            ? throw new ArgumentException($"{property} must not be an empty GUID.")
            : FormatGuid(id);

    private static string FormatGuid(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    // Header names are HTTP tokens (RFC 9110). Validated here because batch parts are written as raw text, where a
    // separator or line break in a name would corrupt the multipart body.
    private static void ValidateName(string name)
    {
        if (string.IsNullOrEmpty(name) || !name.All(IsTokenChar))
            throw new ArgumentException($"'{name}' is not a valid header name.");
    }

    private static bool IsTokenChar(char c) => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c, StringComparison.Ordinal);

    // Headers the client sets for each request, or that describe the HTTP message rather than the operation. Sent with
    // every request they would fail at send time, corrupt a batch part, or change what every request does.
    private static readonly Dictionary<string, string> SetPerRequest = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Authorization"] = "the client sets it from its credential or token provider, and refreshes the token when it " +
                            "expires. To act as another user, set CallerObjectId",
        ["Accept"] = "each request sets it to the format its builder reads, and the client reads every response as JSON",
        ["If-Match"] = "it makes a write depend on the version of one record. Set it on that request, with WithETag or " +
                       "an UpsertConflictResolution",
        ["If-None-Match"] = "it makes a write depend on whether one record exists. Set it on that request, with an " +
                            "UpsertConflictResolution",
        ["Content-ID"] = "it numbers the operations of a batch, and the batch builder sets it",
        ["Host"] = ConnectionHeader,
        ["Connection"] = ConnectionHeader,
        ["Keep-Alive"] = ConnectionHeader,
        ["Proxy-Connection"] = ConnectionHeader,
        ["Transfer-Encoding"] = ConnectionHeader,
        ["TE"] = ConnectionHeader,
        ["Trailer"] = ConnectionHeader,
        ["Upgrade"] = ConnectionHeader
    };

    private const string ConnectionHeader = "it controls the HTTP connection, which the HTTP stack manages";

    private static void ThrowIfSetPerRequest(string name)
    {
        if (SetPerRequest.TryGetValue(name, out var reason))
            throw new ArgumentException($"The '{name}' header cannot be set in {nameof(Headers)}: {reason}.");

        // .NET keeps content headers (Content-Type, Content-Length, ...) apart from request headers and refuses them on a
        // request, which is what the HTTP transport would do on every send. Asking it here keeps the two in agreement.
        using var probe = new HttpRequestMessage();
        if (!probe.Headers.TryAddWithoutValidation(name, "x"))
        {
            throw new ArgumentException(
                $"The '{name}' header cannot be set in {nameof(Headers)}: it is a content header, which describes a " +
                "request body, and the client sets it for each request that has one.");
        }
    }

    // Values must be printable ASCII (a tab is allowed). A line break or other control character would inject headers
    // into the raw text of a batch part, and the HTTP stack refuses a request header that is not ASCII when it sends it.
    private static string ValidateValue(string name, string? value)
    {
        if (value == null)
            throw new ArgumentException($"The value of the '{name}' header must not be null.");

        foreach (var c in value)
        {
            if (c is not ('\t' or >= ' ' and <= '~'))
            {
                throw new ArgumentException(c is '\r' or '\n'
                    ? $"The value of the '{name}' header must not contain line breaks."
                    : $"The value of the '{name}' header must be printable ASCII; it contains U+{(int)c:X4}.");
            }
        }

        return value;
    }
}

/// <summary>
/// The custom business logic to bypass with <see cref="DataverseRequestOptions.BypassBusinessLogic"/>. Combine the
/// values to bypass both.
/// </summary>
[Flags]
public enum BusinessLogicBypass
{
    /// <summary>Run all business logic.</summary>
    None = 0,

    /// <summary>Bypass custom synchronous plug-ins and workflows (<c>CustomSync</c>).</summary>
    CustomSync = 1,

    /// <summary>Bypass custom asynchronous plug-ins and workflows, but not Power Automate flows (<c>CustomAsync</c>).</summary>
    CustomAsync = 2
}
