using System.Reflection;

namespace Dataverse.Fluent.Schema;

/// <summary>Options for <see cref="DataverseSchemaValidator"/>.</summary>
public sealed class SchemaValidationOptions
{
    /// <summary>
    /// Whether each model's columns are also checked with a live request: one <c>GET</c> per model that selects every
    /// mapped column for a random ID. Dataverse rejects a column it cannot select (HTTP 400) before it looks for the
    /// record, so a 404 proves every column can be selected. The request reads no data. Default: <see langword="true"/>.
    /// </summary>
    public bool CheckSelect { get; set; } = true;

    /// <summary>
    /// Whether a choice column mapped to an enum has its options compared with the enum's members, which costs one
    /// metadata request per such column. Default: <see langword="true"/>.
    /// </summary>
    public bool CheckChoiceEnums { get; set; } = true;

    /// <summary>
    /// Codes of findings to leave out of the report for every model, for example
    /// <c>SchemaCodes.OptionWithoutEnumMember</c>. Comparison ignores case. A code that is not in
    /// <see cref="SchemaCodes"/> makes validation throw <see cref="ArgumentException"/>. To leave a finding out for one
    /// model or property, use <see cref="Ignore"/>.
    /// </summary>
    public ISet<string> IgnoreCodes { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private readonly List<(string Code, Type Model, string? Property)> _ignored = [];

    /// <summary>
    /// Leaves findings with <paramref name="code"/> out of the report for one model, or for one of its properties, so
    /// that one justified exception does not turn the check off everywhere.
    /// </summary>
    /// <param name="code">The code to leave out, one of <see cref="SchemaCodes"/>.</param>
    /// <param name="model">The model. Models derived from it are covered as well, so a base class stands for each model that inherits from it.</param>
    /// <param name="property">The property's name, or <see langword="null"/> for every finding with the code on the model.</param>
    /// <returns>The same options, for chaining.</returns>
    /// <exception cref="ArgumentException"><paramref name="code"/> is not in <see cref="SchemaCodes"/>, or <paramref name="model"/> has no public property named <paramref name="property"/>.</exception>
    /// <example>
    /// <code>
    /// var options = new SchemaValidationOptions()
    ///     .Ignore(SchemaCodes.MissingLookupTarget, typeof(Incident), nameof(Incident.RegardingObjectId));
    /// </code>
    /// </example>
    public SchemaValidationOptions Ignore(string code, Type model, string? property = null)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(model);

        if (!SchemaCodes.IsKnown(code))
            throw new ArgumentException($"'{code}' is not a finding code. The codes are the constants of SchemaCodes.", nameof(code));

        if (property is not null && !model.GetProperties(BindingFlags.Public | BindingFlags.Instance).Any(p => p.Name == property))
            throw new ArgumentException($"{model.Name} has no public property named '{property}'.", nameof(property));

        _ignored.Add((code, model, property));
        return this;
    }

    /// <summary>Whether a finding with <paramref name="code"/> on <paramref name="model"/> (and <paramref name="property"/>, when it has one) is left out.</summary>
    internal bool Ignores(string code, Type model, PropertyInfo? property)
    {
        if (IgnoreCodes.Contains(code))
            return true;

        foreach (var ignored in _ignored)
        {
            if (string.Equals(ignored.Code, code, StringComparison.OrdinalIgnoreCase)
                && ignored.Model.IsAssignableFrom(model)
                && (ignored.Property is null || ignored.Property == property?.Name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether every one of <paramref name="codes"/> is left out, so the check that reports them has nothing to report.</summary>
    internal bool IgnoresAll(Type model, PropertyInfo? property, params ReadOnlySpan<string> codes)
    {
        foreach (var code in codes)
        {
            if (!Ignores(code, model, property))
                return false;
        }

        return true;
    }

    /// <summary>
    /// The mappings the models are read with: what each type's table, entity set and columns are. The default is
    /// <see cref="DataverseTypeMapping.Mappings"/>, which is what every client in the process maps with, so a test
    /// that validates the application's models leaves it alone.
    /// </summary>
    /// <remarks>
    /// Set it to check models that the process's clients do not map: <c>new DataverseMappings(new MyResolver())</c>
    /// reads them by that resolver without registering it for the process.
    /// </remarks>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    public DataverseMappings Mappings
    {
        get;
        set => field = value ?? throw new ArgumentNullException(nameof(value));
    } = DataverseTypeMapping.Mappings;

    /// <summary>
    /// How many tables are read from the environment at the same time. Default: 4.
    /// </summary>
    public int MaxDegreeOfParallelism { get; set; } = 4;
}
