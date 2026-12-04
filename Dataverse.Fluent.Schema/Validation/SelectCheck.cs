using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Dataverse.Fluent.Models;
using Dataverse.Fluent.Schema.Metadata;

namespace Dataverse.Fluent.Schema.Validation;

/// <summary>
/// Retrieves a random ID with every mapped column in <c>$select</c>. Dataverse checks the <c>$select</c> before it looks
/// for the record: a 404 proves every column can be selected, and a 400 names the first one that cannot
/// ("Could not find a property named 'x' on type 'Microsoft.Dynamics.CRM.account'"). That one is removed and the request
/// sent again; a 400 that names no column is narrowed down by halving the list.
/// <para>
/// A 400 that names no column may not be about the <c>$select</c> at all: a table can answer every retrieve by ID that
/// way. Before any column is blamed for one, the same retrieve is sent once without a <c>$select</c>. When that fails
/// with 400 too, the check cannot tell the columns apart, so it stops and reports that it could not run.
/// </para>
/// <para>
/// It also reports that it could not run when the caller may not read the table (401 or 403). Any other failure is
/// thrown.
/// </para>
/// </summary>
internal sealed partial class SelectCheck
{
    // A direct GET fails above about 29,700 characters (see LongUrlTests); stay far below.
    private const int MaxSelectLength = 6000;

    private readonly SchemaReader _reader;
    private readonly ModelChecker _checker;
    private Dictionary<string, DataverseMemberMapping> _members = [];
    private bool _stopped;
    private bool _retrieveProved;

    public SelectCheck(SchemaReader reader, ModelChecker checker)
    {
        _reader = reader;
        _checker = checker;
    }

    public async Task RunAsync(TableSchema table, DataverseEntityMapping mapping, IReadOnlySet<string> knownBad, CancellationToken ct)
    {
        _members = mapping.Members
            .Where(m => m.Kind is DataverseMemberKind.Column or DataverseMemberKind.Lookup or DataverseMemberKind.PolymorphicLookup
                && !m.Name.Contains('@', StringComparison.Ordinal) && !knownBad.Contains(m.Name))
            .GroupBy(m => m.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        foreach (var chunk in Chunk(_members.Keys))
        {
            await CheckAsync(table.EntitySetName, chunk, ct).ConfigureAwait(false);
            if (_stopped)
                return;
        }
    }

    private async Task CheckAsync(string entitySet, List<string> names, CancellationToken ct)
    {
        while (names.Count > 0 && !_stopped)
        {
            try
            {
                await _reader.GetAsync($"{entitySet}({Guid.NewGuid()})?$select={string.Join(",", names)}", ct).ConfigureAwait(false);
                return;
            }
            catch (DataverseException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                return;
            }
            catch (DataverseException ex) when (ex.StatusCode == HttpStatusCode.BadRequest)
            {
                var named = UnknownProperty().Match(ex.Message) is { Success: true } match ? match.Groups[1].Value : null;
                if (named is not null && names.Remove(named))
                {
                    Reject(named, ex.Message);
                    continue;
                }

                if (!await RetrieveWorksAsync(entitySet, ct).ConfigureAwait(false))
                    return;

                if (names.Count == 1)
                {
                    Reject(names[0], ex.Message);
                    return;
                }

                var half = names.Count / 2;
                await CheckAsync(entitySet, names[..half], ct).ConfigureAwait(false);
                await CheckAsync(entitySet, names[half..], ct).ConfigureAwait(false);
                return;
            }
            catch (DataverseException ex) when (CannotRead(ex))
            {
                Stop($"{(int)ex.StatusCode} {ex.Message}");
                return;
            }
        }
    }

    // The caller is not allowed to read the table: the check cannot run for it, which is worth knowing and no more.
    // Any other failure (429, 500, 503) is thrown, as it is from a metadata request: a check skipped because the
    // environment was busy would let the run pass or fail by chance (#231).
    private static bool CannotRead(DataverseException ex)
        => ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;

    // Whether a retrieve of a random ID that selects nothing gets past the request's validation (a 404). Asked once per
    // model, the first time a 400 names no column. A 400 here means the table rejects the retrieve whatever it selects.
    private async Task<bool> RetrieveWorksAsync(string entitySet, CancellationToken ct)
    {
        if (_retrieveProved)
            return true;

        try
        {
            await _reader.GetAsync($"{entitySet}({Guid.NewGuid()})", ct).ConfigureAwait(false);
        }
        catch (DataverseException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
        }
        catch (DataverseException ex) when (ex.StatusCode == HttpStatusCode.BadRequest)
        {
            Stop($"a retrieve from '{entitySet}' answers 400 whatever it selects: {TrimErrorCode(ex.Message)}");
            return false;
        }
        catch (DataverseException ex) when (CannotRead(ex))
        {
            Stop($"{(int)ex.StatusCode} {ex.Message}");
            return false;
        }

        return _retrieveProved = true;
    }

    private void Stop(string reason)
    {
        _stopped = true;
        _checker.Add(SchemaCodes.SelectCheckSkipped, SchemaSeverity.Info, null, $"The live $select check could not run: {reason}");
    }

    private void Reject(string name, string message)
    {
        var member = _members[name];
        _checker.Add(SchemaCodes.RejectedBySelect, SchemaSeverity.Error, member.Property,
            $"Dataverse rejects '{name}' in a $select: {TrimErrorCode(message)}");
    }

    private static IEnumerable<List<string>> Chunk(IEnumerable<string> names)
    {
        var chunk = new List<string>();
        var length = 0;
        foreach (var name in names)
        {
            if (chunk.Count > 0 && length + name.Length + 1 > MaxSelectLength)
            {
                yield return chunk;
                chunk = [];
                length = 0;
            }

            chunk.Add(name);
            length += name.Length + 1;
        }

        if (chunk.Count > 0)
            yield return chunk;
    }

    private static string TrimErrorCode(string message)
    {
        var at = message.LastIndexOf(" (ErrorCode:", StringComparison.Ordinal);
        var text = new StringBuilder(at > 0 ? message[..at] : message);
        return text.ToString();
    }

    [GeneratedRegex("property named '([^']+)'", RegexOptions.CultureInvariant)]
    private static partial Regex UnknownProperty();
}
