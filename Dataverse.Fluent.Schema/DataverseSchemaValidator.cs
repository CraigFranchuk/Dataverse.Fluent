using System.Reflection;
using Dataverse.Fluent.Schema.Metadata;
using Dataverse.Fluent.Schema.Validation;

namespace Dataverse.Fluent.Schema;

/// <summary>
/// Checks models against an environment's metadata: that each mapped table, column, lookup and navigation property
/// exists under the name the model uses, that each property's type can hold its column, and that <c>SetFrom</c> does not
/// send values Dataverse ignores.
/// </summary>
/// <remarks>
/// <para>
/// Validation reads metadata with <c>GET</c> requests only (<c>EntityDefinitions</c>, plus one retrieve of a random ID
/// per model for the <c>$select</c> check), and changes nothing. Run it from an integration test or a CI step; the
/// client itself never reads metadata.
/// </para>
/// <para>
/// Columns that exist in Dataverse but are not on a model are never reported: a model only needs the columns it uses.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// [Fact]
/// public async Task Models_MatchTheEnvironment()
/// {
///     var report = await DataverseSchemaValidator.ValidateAsync(client.Transport, typeof(Account).Assembly);
///     report.ThrowIfAny(SchemaSeverity.Warning);
/// }
/// </code>
/// </example>
public static class DataverseSchemaValidator
{
    /// <summary>Validates every model in <paramref name="assembly"/> (see <see cref="FindModels"/>).</summary>
    /// <param name="transport">The environment to compare with, for example <c>client.Transport</c>.</param>
    /// <param name="assembly">The assembly that holds the models.</param>
    /// <param name="options">Which checks to run and which findings to leave out.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The findings. Validation never throws for a mismatch; call <see cref="SchemaReport.ThrowIfAny"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="assembly"/> has no models, so the run would check nothing and pass; or
    /// <paramref name="options"/> ignores a code that is not in <see cref="SchemaCodes"/>.
    /// </exception>
    /// <exception cref="Models.DataverseException">A metadata request failed, for example because the caller cannot read metadata.</exception>
    public static Task<SchemaReport> ValidateAsync(IDataverseTransport transport, Assembly assembly, SchemaValidationOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        // Models that moved to another assembly, or a resolver that was not registered, would otherwise leave a run
        // that checks nothing and passes.
        var models = FindModels(assembly, options?.Mappings);
        if (models.Count == 0)
        {
            throw new ArgumentException(
                $"{assembly.GetName().Name} has no models: no class is mapped with [DataverseEntity] or [EntitySet], or by a registered IDataverseNameResolver.",
                nameof(assembly));
        }

        return ValidateAsync(transport, models, options, ct);
    }

    /// <summary>Validates the given models.</summary>
    /// <param name="transport">The environment to compare with, for example <c>client.Transport</c>.</param>
    /// <param name="models">The model types. A type that is not mapped to a table is reported as <see cref="SchemaCodes.InvalidMapping"/>.</param>
    /// <param name="options">Which checks to run and which findings to leave out.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The findings. Validation never throws for a mismatch; call <see cref="SchemaReport.ThrowIfAny"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="options"/> ignores a code that is not in <see cref="SchemaCodes"/>.</exception>
    /// <exception cref="Models.DataverseException">A metadata request failed, for example because the caller cannot read metadata.</exception>
    /// <exception cref="NotSupportedException">A metadata response was paged (it carried <c>@odata.nextLink</c>); the validator reads one page.</exception>
    public static Task<SchemaReport> ValidateAsync(IDataverseTransport transport, IEnumerable<Type> models, SchemaValidationOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(models);
        options ??= new SchemaValidationOptions();

        // A mistyped code would be ignored itself, and the findings it was meant to leave out would stay in the report.
        var unknown = options.IgnoreCodes.Where(c => !SchemaCodes.IsKnown(c)).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (unknown.Count > 0)
        {
            throw new ArgumentException(
                $"IgnoreCodes: {string.Join(", ", unknown.Select(c => $"'{c}'"))} {(unknown.Count == 1 ? "is not a finding code" : "are not finding codes")}. The codes are the constants of SchemaCodes, for example SchemaCodes.{nameof(SchemaCodes.OptionWithoutEnumMember)} (\"{SchemaCodes.OptionWithoutEnumMember}\").",
                nameof(options));
        }

        return RunAsync(transport, [.. models.Distinct()], options, ct);
    }

    private static async Task<SchemaReport> RunAsync(IDataverseTransport transport, List<Type> types, SchemaValidationOptions options, CancellationToken ct)
    {
        using var reader = new SchemaReader(transport, options.MaxDegreeOfParallelism);
        var results = await Task.WhenAll(types.Select(t => new ModelChecker(reader, options, t).CheckAsync(ct))).ConfigureAwait(false);

        // A property inherited by several models is reported for each of them: they can be mapped to different tables.
        return new SchemaReport(types, [.. results.SelectMany(r => r)]);
    }

    /// <summary>
    /// The models in <paramref name="assembly"/>: its non-abstract, non-generic classes that are mapped to a table, or
    /// whose mapping attributes are invalid (so they are reported rather than skipped).
    /// </summary>
    /// <param name="assembly">The assembly to search.</param>
    /// <param name="mappings">The mappings that say which classes are mapped to a table. The default is
    /// <see cref="DataverseTypeMapping.Mappings"/>: the library's attributes and the registered resolvers.</param>
    public static IReadOnlyList<Type> FindModels(Assembly assembly, DataverseMappings? mappings = null)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        mappings ??= DataverseTypeMapping.Mappings;

        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = [.. ex.Types.OfType<Type>()];
        }

        return types
            .Where(t => t is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false }
                && !t.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), inherit: false)
                && IsModel(t, mappings))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsModel(Type type, DataverseMappings mappings)
    {
        try
        {
            // Mapped to a table, by an attribute or a resolver: a model, even when its properties are mapped wrongly.
            if (mappings.IsMapped(type))
                return true;

            try
            {
                mappings.For(type);
                return false;
            }
            catch (InvalidOperationException)
            {
                // Not mapped to a table, and its properties are mapped wrongly. That is a model to report only when it
                // uses the library's attributes: a plain class with a DataverseReference property (a request, say)
                // throws as well.
                return UsesMappingAttributes(type);
            }
        }
        catch (Exception ex) when (ex is TypeLoadException or IOException or BadImageFormatException or ArgumentException or NotSupportedException)
        {
            // A class whose members cannot be read (a missing dependency, for example) is not one of the models.
            return false;
        }
    }

    private static bool UsesMappingAttributes(Type type)
    {
        var library = typeof(DataverseEntityAttribute).Assembly;
        return type.GetCustomAttributes(inherit: true)
            .Concat(type.GetProperties(BindingFlags.Public | BindingFlags.Instance).SelectMany(p => p.GetCustomAttributes(inherit: true)))
            .Any(a => a.GetType().Assembly == library);
    }
}
