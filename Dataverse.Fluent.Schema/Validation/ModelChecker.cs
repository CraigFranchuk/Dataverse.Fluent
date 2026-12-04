using System.Reflection;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Schema.Metadata;

namespace Dataverse.Fluent.Schema.Validation;

/// <summary>Compares one model with its table's metadata and collects the findings.</summary>
internal sealed class ModelChecker
{
    private const string FormattedValue = "OData.Community.Display.V1.FormattedValue";

    private readonly SchemaReader _reader;
    private readonly SchemaValidationOptions _options;
    private readonly Type _model;
    private readonly List<SchemaFinding> _findings = [];

    // Columns already reported as missing or unselectable, so the live $select check does not report them again.
    private readonly HashSet<string> _knownBad = new(StringComparer.Ordinal);

    public ModelChecker(SchemaReader reader, SchemaValidationOptions options, Type model)
    {
        _reader = reader;
        _options = options;
        _model = model;
    }

    public async Task<IReadOnlyList<SchemaFinding>> CheckAsync(CancellationToken ct)
    {
        DataverseEntityMapping mapping;
        try
        {
            mapping = DataverseEntityMapping.For(_model);
        }
        catch (InvalidOperationException ex)
        {
            Add(SchemaCodes.InvalidMapping, SchemaSeverity.Error, null, ex.Message);
            return _findings;
        }
        catch (Exception ex) when (ex is TypeLoadException or IOException or BadImageFormatException or ArgumentException or NotSupportedException)
        {
            // An attribute that rejects its arguments, or a property type that cannot be loaded. The client fails on
            // the model the same way, and the other models are still checked.
            Add(SchemaCodes.InvalidMapping, SchemaSeverity.Error, null, $"{_model.Name} cannot be read ({ex.GetType().Name}): {ex.Message}");
            return _findings;
        }

        if (!mapping.IsMapped)
        {
            Add(SchemaCodes.InvalidMapping, SchemaSeverity.Error, null,
                $"{_model.Name} is not mapped to a table: it has no [DataverseEntity] or [EntitySet] attribute, and no registered resolver maps it.");
            return _findings;
        }

        var table = await ResolveTableAsync(mapping, ct).ConfigureAwait(false);
        if (table is null)
            return _findings;

        foreach (var member in mapping.Members)
        {
            switch (member.Kind)
            {
                case DataverseMemberKind.Column:
                    await CheckColumnAsync(table, member, ct).ConfigureAwait(false);
                    break;
                case DataverseMemberKind.Lookup:
                    await CheckLookupAsync(table, member, ct).ConfigureAwait(false);
                    break;
                case DataverseMemberKind.PolymorphicLookup:
                    await CheckPolymorphicLookupAsync(table, member, ct).ConfigureAwait(false);
                    break;
                case DataverseMemberKind.Navigation:
                    await CheckNavigationAsync(table, member, ct).ConfigureAwait(false);
                    break;
            }
        }

        // Nothing to request when both of the check's findings are left out for the model.
        if (_options.CheckSelect && !_options.IgnoresAll(_model, null, SchemaCodes.RejectedBySelect, SchemaCodes.SelectCheckSkipped))
            await new SelectCheck(_reader, this).RunAsync(table, mapping, _knownBad, ct).ConfigureAwait(false);

        return _findings;
    }

    // ───────── Table ─────────

    private async Task<TableSchema?> ResolveTableAsync(DataverseEntityMapping mapping, CancellationToken ct)
    {
        if (mapping.LogicalName is { } logicalName)
        {
            var table = await _reader.GetTableAsync(logicalName, ct).ConfigureAwait(false);
            if (table is null)
            {
                var all = await _reader.GetAllTablesAsync(ct).ConfigureAwait(false);
                Add(SchemaCodes.TableNotFound, SchemaSeverity.Error, null, $"Table '{logicalName}' does not exist.",
                    NameSuggestions.DidYouMean(logicalName, all.Select(t => t.LogicalName)));
                return null;
            }

            // The table was found under the model's name, which the metadata lookup and the reader's cache may match
            // without case. The client sends the name as the model writes it (in @odata.type, FetchXML and a
            // DataverseReference), so it must be the table's own (#228).
            if (!string.Equals(table.LogicalName, logicalName, StringComparison.Ordinal))
            {
                Add(SchemaCodes.LogicalNameCaseMismatch, SchemaSeverity.Error, null,
                    $"The table's logical name is '{table.LogicalName}', not '{logicalName}': names are compared with their case.",
                    fix: SchemaFix.SetLogicalName(table.LogicalName));
            }

            if (!string.Equals(table.EntitySetName, mapping.EntitySet, StringComparison.Ordinal))
            {
                Add(SchemaCodes.EntitySetMismatch, SchemaSeverity.Error, null,
                    $"The entity set of '{table.LogicalName}' is '{table.EntitySetName}', not '{mapping.EntitySet}'.",
                    fix: SchemaFix.SetEntitySet(table.EntitySetName));
            }

            return table;
        }

        var entitySet = mapping.EntitySet!;
        var found = await _reader.FindLogicalNameAsync(entitySet, ct).ConfigureAwait(false);
        if (found is null)
        {
            var all = await _reader.GetAllTablesAsync(ct).ConfigureAwait(false);
            Add(SchemaCodes.TableNotFound, SchemaSeverity.Error, null, $"No table has the entity set '{entitySet}'.",
                NameSuggestions.DidYouMean(entitySet, all.Select(t => t.EntitySetName)));
            return null;
        }

        return await _reader.GetTableAsync(found, ct).ConfigureAwait(false);
    }

    // ───────── Columns ─────────

    private async Task CheckColumnAsync(TableSchema table, DataverseMemberMapping member, CancellationToken ct)
    {
        var name = member.Name;
        if (name.Contains('@', StringComparison.Ordinal))
        {
            CheckAnnotation(table, member);
            return;
        }

        // A lookup read by its value name without [DataverseLookup].
        if (IsValueName(name, out var lookupName))
        {
            await CheckLookupValueColumnAsync(table, member, lookupName, ct).ConfigureAwait(false);
            return;
        }

        var column = table.Column(name);
        if (column is null)
        {
            _knownBad.Add(name);
            Add(SchemaCodes.ColumnNotFound, SchemaSeverity.Error, member.Property, $"Column '{name}' does not exist on {table.LogicalName}.",
                NameSuggestions.DidYouMean(name, table.Columns.Values.Where(c => !table.IsCompanion(c)).Select(c => c.LogicalName)));
            return;
        }

        if (table.IsCompanion(column))
        {
            _knownBad.Add(name);
            Add(SchemaCodes.CompanionColumn, SchemaSeverity.Error, member.Property,
                $"'{name}' is the display value of '{column.AttributeOf}', which the Web API returns as an annotation, not as a column.",
                CompanionSuggestion(table, column));
            return;
        }

        if (column.IsLookup)
        {
            // The live check would report it again only when no navigation property has the same name (see
            // SchemaContractTests; checked 2026-11-20).
            _knownBad.Add(name);

            // A lookup to one table is mapped with its entity set and the navigation property it is bound through,
            // which a custom lookup names by its schema name: the same mapping DVS028 gives (#229). A lookup that
            // cannot be written by an operation is kept out of it, unless the property is marked already.
            SchemaFix? map = null;
            if (column.Targets.Count == 1
                && table.NavigationPropertyFor(name, column.Targets[0]) is { } navigation
                && (await _reader.GetEntitySetsAsync(column.Targets, ct).ConfigureAwait(false))[column.Targets[0]] is { } entitySet)
            {
                var readOnly = !column.IsValidForCreate && !column.IsValidForUpdate ? DataverseOperation.CreateAndUpdate
                    : !column.IsValidForUpdate ? DataverseOperation.Update
                    : DataverseOperation.None;
                map = SchemaFix.MapAsLookup(name, entitySet, navigation, member.ReadOnlyFor.HasFlag(readOnly) ? DataverseOperation.None : readOnly);
            }

            // [DataverseLookup] with an entity set maps a Guid: on another type the mapping is advice, not a fix.
            var isGuid = Underlying(member.Property.PropertyType) == typeof(Guid);
            Add(SchemaCodes.LookupMappedAsColumn, SchemaSeverity.Error, member.Property,
                $"'{name}' is a lookup, which Dataverse returns as '_{name}_value', so the property is never filled.",
                map is not null
                    ? isGuid ? null : $"Declare it as Guid? and {map.Description}."
                    : column.Targets.Count > 1
                        ? $"Map it as a DataverseReference with [DataverseLookup(\"{name}\")] and a [DataverseLookupTarget] for each of {string.Join(", ", column.Targets)}."
                        : $"Map it with [DataverseLookup(\"{name}\", \"entityset\")].",
                isGuid ? map : null);
            return;
        }

        CheckType(column, member);

        // The options are not requested when both of the findings they lead to are left out.
        var checkEnum = _options.CheckChoiceEnums
            && !_options.IgnoresAll(_model, member.Property, SchemaCodes.EnumValueNotAnOption, SchemaCodes.OptionWithoutEnumMember);

        if (checkEnum && column.IsChoice && Underlying(member.Property.PropertyType) is { IsEnum: true } enumType && !HasConverter(member.Property))
            await CheckEnumAsync(table, column, member, enumType, ct).ConfigureAwait(false);

        // A multi-select column mapped as a list of an enum: its members are checked against the options in the same way.
        if (checkEnum && column.IsMultiSelectChoice && ClrTypeRules.MultiSelectValueType(member.Property.PropertyType) is { IsEnum: true } valueEnum
            && !HasConverter(member.Property))
        {
            await CheckEnumAsync(table, column, member, valueEnum, ct).ConfigureAwait(false);
        }

        CheckWritable(column, member);
        CheckNullable(column, member);
    }

    private async Task CheckLookupValueColumnAsync(TableSchema table, DataverseMemberMapping member, string lookupName, CancellationToken ct)
    {
        var column = table.Column(lookupName);
        if (column is null || !column.IsLookup)
        {
            _knownBad.Add(member.Name);
            Add(SchemaCodes.LookupNotFound, SchemaSeverity.Error, member.Property,
                column is null
                    ? $"'{member.Name}' reads the lookup '{lookupName}', which does not exist on {table.LogicalName}."
                    : $"'{member.Name}' reads a lookup, but '{lookupName}' is a {column.Description} column.",
                column is null ? NameSuggestions.DidYouMean(lookupName, table.Columns.Values.Where(c => c.IsLookup).Select(c => c.LogicalName)) : null);
            return;
        }

        CheckType(column, member);
        CheckNullable(column, member);

        // Read by its value name, so it is read-only: Dataverse rejects a write under that name with HTTP 400 ("use
        // navigation properties instead"; checked 2026-11-20), and the client never sends one. [DataverseLookup] reads
        // the same name and writes a bind, so a lookup the model could write gets a hint. One Dataverse sets itself
        // (createdby, say), or one marked read-only for both operations, is read on purpose.
        var canBeWritten = column.IsValidForCreate || column.IsValidForUpdate;
        if (canBeWritten && member.ReadOnlyFor != DataverseOperation.CreateAndUpdate)
        {
            SchemaFix? fix = null;

            // [DataverseLookup] with an entity set maps a Guid; a DataverseReference needs targets instead.
            if (column.Targets.Count == 1 && Underlying(member.Property.PropertyType) == typeof(Guid)
                && table.NavigationPropertyFor(lookupName, column.Targets[0]) is { } navigation
                && (await _reader.GetEntitySetsAsync(column.Targets, ct).ConfigureAwait(false))[column.Targets[0]] is { } entitySet)
            {
                // A lookup that can be set on create only must not be sent on update once it is mapped, so the fix
                // adds that marker unless the property has it.
                fix = SchemaFix.MapAsLookup(lookupName, entitySet, navigation,
                    !column.IsValidForUpdate && !member.ReadOnlyFor.HasFlag(DataverseOperation.Update) ? DataverseOperation.Update : DataverseOperation.None);
            }

            Add(SchemaCodes.LookupReadByValueName, SchemaSeverity.Info, member.Property,
                $"'{member.Name}' is read-only: a lookup is not written under its value name. To write '{lookupName}', map it with [DataverseLookup].",
                fix is null
                    ? column.Targets.Count > 1
                        ? $"Map it as a DataverseReference with [DataverseLookup(\"{lookupName}\")] and a [DataverseLookupTarget] per table."
                        : $"Map it with [DataverseLookup(\"{lookupName}\", \"entityset\")]."
                    : null,
                fix);
        }
    }

    private void CheckAnnotation(TableSchema table, DataverseMemberMapping member)
    {
        var name = member.Name;
        var at = name.IndexOf('@', StringComparison.Ordinal);
        var target = name[..at];
        var annotation = name[(at + 1)..];

        // A write-only bind, e.g. "parentcustomerid_account@odata.bind": the navigation property must exist. It is
        // single-valued for a lookup, or collection-valued ("Incident_Tasks@odata.bind", a list of records to relate).
        if (string.Equals(annotation, "odata.bind", StringComparison.OrdinalIgnoreCase))
        {
            var navigations = table.ManyToOne.Select(r => r.NavigationProperty)
                .Concat(table.OneToMany.Select(r => r.NavigationProperty))
                .Concat(table.ManyToMany.Select(r => r.NavigationProperty))
                .ToList();
            if (!navigations.Contains(target, StringComparer.Ordinal))
            {
                Add(SchemaCodes.NavigationNotFound, SchemaSeverity.Error, member.Property, $"Navigation property '{target}' does not exist on {table.LogicalName}.",
                    NameSuggestions.DidYouMean(target, navigations));
            }

            return;
        }

        // A record annotation such as "@odata.etag" annotates no column.
        var columnName = IsValueName(target, out var lookupName) ? lookupName : target;
        var column = target.Length == 0 ? null : table.Column(columnName);
        var isNavigation = table.OneToMany.Any(r => r.NavigationProperty == target) || table.ManyToMany.Any(r => r.NavigationProperty == target);
        if (target.Length > 0 && column is null && !isNavigation)
        {
            Add(SchemaCodes.ColumnNotFound, SchemaSeverity.Error, member.Property, $"'{name}' annotates '{target}', which does not exist on {table.LogicalName}.",
                NameSuggestions.DidYouMean(columnName, table.Columns.Keys));
            return;
        }

        if (column is not null && column.IsLookup && target == columnName)
        {
            Add(SchemaCodes.LookupMappedAsColumn, SchemaSeverity.Error, member.Property,
                $"'{target}' is a lookup, whose annotations Dataverse returns on '_{target}_value', so the property is never filled.",
                $"Use '_{target}_value@{annotation}'.");
            return;
        }

        // "_title_value@...": Dataverse returns a value name, and annotations on it, for a lookup only.
        if (column is not null && target != columnName && !column.IsLookup)
        {
            Add(SchemaCodes.LookupNotFound, SchemaSeverity.Error, member.Property,
                $"'{name}' annotates the value of a lookup, but '{columnName}' is a {column.Description} column, so the property is never filled.",
                $"Use '{columnName}@{annotation}'.");
            return;
        }

        // "prioritycodename@...": the display value of another column is itself returned as an annotation of that one.
        if (column is not null && target == columnName && table.IsCompanion(column))
        {
            Add(SchemaCodes.CompanionColumn, SchemaSeverity.Error, member.Property,
                $"'{name}' annotates '{target}', the display value of '{column.AttributeOf}', which the Web API does not return as a column, so the property is never filled.",
                CompanionSuggestion(table, column));
            return;
        }

        // A misspelled annotation is one Dataverse never returns. Only a name close to one it does return is taken for
        // a misspelling: there are annotations this list does not know. The client reads names without their case.
        if (column is not null && !ColumnAnnotations.Contains(annotation, StringComparer.OrdinalIgnoreCase)
            && NameSuggestions.Closest(annotation, ColumnAnnotations) is [var meant, ..])
        {
            Add(SchemaCodes.AnnotationNotReturned, SchemaSeverity.Error, member.Property,
                $"Dataverse returns no annotation '{annotation}' on '{target}', so the property is never filled.",
                $"Did you mean '{target}@{meant}'?");
        }

        // An annotation is read, never written: the client leaves it out of every payload.
    }

    // The annotations Dataverse returns on a column of a record.
    private static readonly string[] ColumnAnnotations =
    [
        FormattedValue,
        "Microsoft.Dynamics.CRM.lookuplogicalname",
        "Microsoft.Dynamics.CRM.associatednavigationproperty"
    ];

    // A column Dataverse sets or fixes itself is ignored when written (checked 2026-11-20), so SetFrom should not send it.
    // A type the column's values do not fit is an error or a warning. A string that holds an ID or a date as its text
    // works (#227), and gets a hint towards the type that holds the value (#241).
    private void CheckType(ColumnSchema column, DataverseMemberMapping member)
    {
        if (HasConverter(member.Property))
            return;

        var type = member.Property.PropertyType;
        if (ClrTypeRules.Check(column, type) is { } problem)
        {
            Add(problem.Code, problem.Severity, member.Property, problem.Message, problem.Suggestion);
            return;
        }

        if (ClrTypeRules.TypedForm(column, type) is { } typed)
        {
            var kind = typed switch
            {
                nameof(Guid) => column.IsLookup ? "a lookup, read as an ID" : "a uniqueidentifier column",
                nameof(DateOnly) => "a date-only column",
                _ => "a date and time column"
            };
            Add(SchemaCodes.StringOnTypedColumn, SchemaSeverity.Info, member.Property,
                $"'{column.LogicalName}' is {kind}: string holds its text, {typed}? holds its value.",
                fix: SchemaFix.SetType(typed + "?"));
        }
    }

    private void CheckWritable(ColumnSchema column, DataverseMemberMapping member)
    {
        if (!column.IsValidForCreate && !column.IsValidForUpdate)
        {
            if (member.IsWrittenOnCreate || member.IsWrittenOnUpdate)
            {
                Add(SchemaCodes.NotWritable, SchemaSeverity.Warning, member.Property,
                    $"'{column.LogicalName}' cannot be written, but SetFrom sends it{(member.IsWrittenOnUpdate ? "" : " on create")}, where Dataverse ignores it.",
                    fix: SchemaFix.SetReadOnly(DataverseOperation.CreateAndUpdate));
            }
        }
        else if (!column.IsValidForUpdate && member.IsWrittenOnUpdate)
        {
            Add(SchemaCodes.SentOnUpdate, SchemaSeverity.Warning, member.Property,
                $"'{column.LogicalName}' cannot be updated, but SetFrom sends it on update, where Dataverse ignores it.",
                fix: SchemaFix.SetReadOnly(DataverseOperation.Update));
        }
        else if (!column.IsValidForCreate && member.IsWrittenOnCreate)
        {
            // Dataverse accepts such a column on create and ignores it: a contact created with statecode = 1 comes back
            // active (checked 2026-12-03, CreateOnlyColumnContractTests). A [DataverseReadOnly(Create)] marker would
            // also keep it out of updates, where it can be set, so this is a hint without a fix (#233).
            Add(SchemaCodes.NotSetOnCreate, SchemaSeverity.Info, member.Property,
                $"'{column.LogicalName}' cannot be set on create, but SetFrom sends it on create, where Dataverse ignores it without an error.",
                "To create a record with another value, update it after the create.");
        }
    }

    // Dataverse returns an empty column as null (checked 2026-12-01, see NullColumnContractTests), and the client fails
    // the read of that null into a non-nullable value-type property, so a model that holds one for a column that can
    // be empty throws on the first record where it is. An unset bool, number or choice of such a type is also written
    // as its default, false or 0, and Dataverse stores it (checked 2026-12-01, see DefaultValueContractTests), so on
    // update it replaces the column's value; a Guid or a date is not, because SetFrom leaves its default out.
    private void CheckNullable(ColumnSchema column, DataverseMemberMapping member)
    {
        var type = member.Property.PropertyType;
        if (!column.CanBeEmpty || !type.IsValueType || Nullable.GetUnderlyingType(type) is not null || HasConverter(member.Property))
            return;

        var name = ClrTypeRules.Describe(type);
        var message = $"'{column.LogicalName}' can be empty, but {name} cannot: reading a record where it is empty fails.";

        var writesDefault = (member.IsWrittenOnCreate || member.IsWrittenOnUpdate) && (column.IsValidForCreate || column.IsValidForUpdate)
            && type != typeof(Guid) && type != typeof(DateTime) && type != typeof(DateTimeOffset) && type != typeof(DateOnly);
        if (writesDefault)
            message += $" When the property is not set, SetFrom also writes {(type == typeof(bool) ? "false" : "0")} over the column's value.";

        Add(SchemaCodes.NotNullable, SchemaSeverity.Error, member.Property, message, $"Declare it as {name}?.");
    }

    private async Task CheckEnumAsync(TableSchema table, ColumnSchema column, DataverseMemberMapping member, Type enumType, CancellationToken ct)
    {
        if (enumType.IsDefined(typeof(FlagsAttribute), inherit: false))
            return;

        var options = await _reader.GetOptionValuesAsync(table, column, ct).ConfigureAwait(false);
        if (options is null)
            return;

        // An option's value is an int. A member is compared by its full value, whatever the enum's underlying type: one
        // outside the int range is no option, and a ulong member above long.MaxValue is not converted through long.
        var members = Enum.GetValues(enumType).Cast<object>()
            .Select(v => (Name: Enum.GetName(enumType, v)!,
                Value: Enum.GetUnderlyingType(enumType) == typeof(ulong) ? (Int128)Convert.ToUInt64(v, System.Globalization.CultureInfo.InvariantCulture)
                    : Convert.ToInt64(v, System.Globalization.CultureInfo.InvariantCulture)))
            .ToList();

        var unknown = members.Where(m => m.Value < int.MinValue || m.Value > int.MaxValue || !options.Contains((int)m.Value)).ToList();
        if (unknown.Count > 0)
        {
            Add(SchemaCodes.EnumValueNotAnOption, SchemaSeverity.Warning, member.Property,
                $"{enumType.Name} has members that are not options of '{column.LogicalName}': {string.Join(", ", unknown.Select(m => $"{m.Name} = {m.Value}"))}.");
        }

        var unmapped = options.Where(o => members.All(m => m.Value != o)).Order().ToList();
        if (unmapped.Count > 0)
        {
            const int shown = 10;
            var list = string.Join(", ", unmapped.Take(shown)) + (unmapped.Count > shown ? $" and {unmapped.Count - shown} more" : "");
            Add(SchemaCodes.OptionWithoutEnumMember, SchemaSeverity.Info, member.Property,
                $"{unmapped.Count} option{(unmapped.Count == 1 ? "" : "s")} of '{column.LogicalName}' {(unmapped.Count == 1 ? "has" : "have")} no {enumType.Name} member: {list}.");
        }
    }

    // ───────── Lookups ─────────

    private async Task CheckLookupAsync(TableSchema table, DataverseMemberMapping member, CancellationToken ct)
    {
        var lookup = member.Lookup!;
        var column = FindLookupColumn(table, member);
        if (column is null)
            return;

        // The metadata names no table the lookup can point at, so there is nothing to hold the mapped one against.
        if (column.Targets.Count == 0)
        {
            CheckWritable(column, member);
            CheckNullable(column, member);
            return;
        }

        var sets = await _reader.GetEntitySetsAsync(column.Targets, ct).ConfigureAwait(false);
        if (column.Targets.Count > 1)
        {
            Add(SchemaCodes.PolymorphicColumnMappedAsSingleTable, SchemaSeverity.Warning, member.Property,
                $"'{lookup.LogicalName}' can point at {string.Join(", ", column.Targets)}, but is mapped to one table, so a record pointing at another reads its ID without the table.",
                $"Map it as a DataverseReference with [DataverseLookup(\"{lookup.LogicalName}\")] and a [DataverseLookupTarget] per table.");
        }

        var target = column.Targets.FirstOrDefault(t => string.Equals(sets[t], lookup.TargetEntitySet, StringComparison.Ordinal));
        if (target is null)
        {
            if (column.Targets.Count == 1 && sets[column.Targets[0]] is { } expected)
            {
                target = column.Targets[0];
                Add(SchemaCodes.LookupTargetEntitySetMismatch, SchemaSeverity.Error, member.Property,
                    $"'{lookup.LogicalName}' points at {target}, whose entity set is '{expected}', not '{lookup.TargetEntitySet}'.",
                    fix: SchemaFix.SetLookupTargetEntitySet(expected));
            }
            else
            {
                Add(SchemaCodes.LookupTargetEntitySetMismatch, SchemaSeverity.Error, member.Property,
                    $"'{lookup.TargetEntitySet}' is not the entity set of a table '{lookup.LogicalName}' can point at ({string.Join(", ", column.Targets.Select(t => $"{t}: {sets[t]}"))}).");
            }
        }

        if (target is not null && table.NavigationPropertyFor(lookup.LogicalName, target) is { } navigation
            && !string.Equals(navigation, lookup.NavigationProperty, StringComparison.Ordinal))
        {
            Add(SchemaCodes.LookupNavigationPropertyMismatch, SchemaSeverity.Error, member.Property,
                $"'{lookup.LogicalName}' is written through the navigation property '{navigation}', not '{lookup.NavigationProperty}'.",
                fix: SchemaFix.SetLookupNavigationProperty(navigation));
        }

        CheckWritable(column, member);
        CheckNullable(column, member);
    }

    // "contact", "contact and task", "contact, task and lead", and past five names "contact, task, lead, queue and 12 more".
    private static string Listed(List<string> names)
    {
        const int Most = 5;
        if (names.Count == 1)
            return names[0];
        if (names.Count <= Most)
            return $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";
        return $"{string.Join(", ", names.Take(Most - 1))} and {names.Count - Most + 1} more";
    }

    private async Task CheckPolymorphicLookupAsync(TableSchema table, DataverseMemberMapping member, CancellationToken ct)
    {
        var lookup = member.Lookup!;
        var column = FindLookupColumn(table, member);
        if (column is null)
            return;

        // The metadata names no table the lookup can point at, so the mapped ones cannot be told right from wrong.
        if (column.Targets.Count == 0)
        {
            CheckWritable(column, member);
            return;
        }

        var sets = await _reader.GetEntitySetsAsync(column.Targets.Concat(member.Targets.Select(t => t.LogicalName)), ct).ConfigureAwait(false);
        var mapped = member.Targets.ToDictionary(t => t.LogicalName, StringComparer.OrdinalIgnoreCase);

        // One finding for the property, however many tables it leaves out: a regarding lookup can point at every table
        // enabled for activities, and how many that is depends on the environment (#225).
        var missing = column.Targets.Where(t => !mapped.ContainsKey(t)).ToList();
        if (missing.Count > 0)
        {
            var addable = missing
                .Select(t => (Table: t, Set: sets[t], Navigation: table.NavigationPropertyFor(lookup.LogicalName, t)))
                .Where(t => t.Set is not null && t.Navigation is not null)
                .Select(t => new SchemaLookupTarget(t.Table, t.Set!, t.Navigation!))
                .ToList();

            Add(SchemaCodes.MissingLookupTarget, SchemaSeverity.Warning, member.Property,
                $"'{lookup.LogicalName}' can also point at {Listed(missing)}; a retrieved record pointing at {(missing.Count == 1 ? "it" : "one of them")} cannot be written back.",
                fix: addable.Count > 0 ? SchemaFix.AddLookupTargets(addable) : null);
        }

        foreach (var target in column.Targets)
        {
            var entitySet = sets[target];
            var navigation = table.NavigationPropertyFor(lookup.LogicalName, target);
            if (!mapped.TryGetValue(target, out var declared))
                continue;

            var problems = new List<string>();
            if (entitySet is not null && !string.Equals(entitySet, declared.EntitySet, StringComparison.Ordinal))
                problems.Add($"its entity set is '{entitySet}', not '{declared.EntitySet}'");
            if (navigation is not null && !string.Equals(navigation, declared.NavigationProperty, StringComparison.Ordinal))
                problems.Add($"it is written through '{navigation}', not '{declared.NavigationProperty}'");

            if (problems.Count > 0)
            {
                Add(SchemaCodes.LookupTargetMismatch, SchemaSeverity.Error, member.Property,
                    $"Target {target} of '{lookup.LogicalName}': {string.Join(", and ", problems)}.",
                    fix: SchemaFix.SetLookupTarget(declared.LogicalName, entitySet ?? declared.EntitySet, navigation ?? declared.NavigationProperty));
            }
        }

        foreach (var declared in member.Targets.Where(t => !column.Targets.Contains(t.LogicalName, StringComparer.OrdinalIgnoreCase)))
        {
            Add(SchemaCodes.UnknownLookupTarget, SchemaSeverity.Error, member.Property,
                $"'{lookup.LogicalName}' cannot point at {declared.LogicalName}; it can point at {string.Join(", ", column.Targets)}.");
        }

        CheckWritable(column, member);
    }

    private ColumnSchema? FindLookupColumn(TableSchema table, DataverseMemberMapping member)
    {
        var name = member.Lookup!.LogicalName;
        var column = table.Column(name);
        if (column is not null && column.IsLookup)
            return column;

        _knownBad.Add(member.Name);
        Add(SchemaCodes.LookupNotFound, SchemaSeverity.Error, member.Property,
            column is null ? $"Lookup '{name}' does not exist on {table.LogicalName}." : $"'{name}' is a {column.Description} column, not a lookup.",
            column is null ? NameSuggestions.DidYouMean(name, table.Columns.Values.Where(c => c.IsLookup).Select(c => c.LogicalName)) : null);
        return null;
    }

    // ───────── Navigation properties ─────────

    private async Task CheckNavigationAsync(TableSchema table, DataverseMemberMapping member, CancellationToken ct)
    {
        var name = member.Name;
        string? related;
        if (member.IsCollection)
        {
            related = table.OneToMany.FirstOrDefault(r => r.NavigationProperty == name)?.ReferencingEntity
                ?? table.ManyToMany.FirstOrDefault(r => r.NavigationProperty == name)?.OtherEntity;
            if (related is null)
            {
                Add(SchemaCodes.CollectionNavigationNotFound, SchemaSeverity.Error, member.Property,
                    $"Collection navigation property '{name}' does not exist on {table.LogicalName}.",
                    NameSuggestions.DidYouMean(name, table.OneToMany.Select(r => r.NavigationProperty).Concat(table.ManyToMany.Select(r => r.NavigationProperty))));
                return;
            }
        }
        else
        {
            related = table.ManyToOne.FirstOrDefault(r => r.NavigationProperty == name)?.ReferencedEntity;
            if (related is null)
            {
                Add(SchemaCodes.NavigationNotFound, SchemaSeverity.Error, member.Property,
                    $"Navigation property '{name}' does not exist on {table.LogicalName}.",
                    NameSuggestions.DidYouMean(name, table.ManyToOne.Select(r => r.NavigationProperty)));
                return;
            }
        }

        // The owner relationship leads to the abstract owner table; the record read is a systemuser or a team.
        if (member.RelatedType is null || string.Equals(related, "owner", StringComparison.OrdinalIgnoreCase))
            return;

        var relatedTable = await RelatedTableAsync(member.RelatedType, ct).ConfigureAwait(false);
        if (relatedTable is not null && !string.Equals(relatedTable, related, StringComparison.OrdinalIgnoreCase))
        {
            Add(SchemaCodes.RelatedTypeMismatch, SchemaSeverity.Warning, member.Property,
                $"'{name}' leads to {related}, but {member.RelatedType.Name} maps {relatedTable}.");
        }
    }

    private async Task<string?> RelatedTableAsync(Type relatedType, CancellationToken ct)
    {
        DataverseEntityMapping mapping;
        try
        {
            mapping = DataverseEntityMapping.For(relatedType);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TypeLoadException or IOException or BadImageFormatException or ArgumentException or NotSupportedException)
        {
            return null; // Reported when the related model itself is validated.
        }

        return mapping.LogicalName
            ?? (mapping.EntitySet is { } set ? await _reader.FindLogicalNameAsync(set, ct).ConfigureAwait(false) : null);
    }

    // ───────── Helpers ─────────

    internal void Add(string code, SchemaSeverity severity, PropertyInfo? property, string message, string? suggestion = null, SchemaFix? fix = null)
    {
        if (_options.Ignores(code, _model, property))
            return;

        _findings.Add(new SchemaFinding(code, severity, _model, property, message, suggestion, fix));
    }

    private static string CompanionSuggestion(TableSchema table, ColumnSchema companion)
    {
        var owner = table.Column(companion.AttributeOf!)!;
        if (owner.IsLookup)
        {
            return companion.AttributeType == "EntityName"
                ? $"Map '{owner.LogicalName}' as a DataverseReference, which carries the table, or read '_{owner.LogicalName}_value@Microsoft.Dynamics.CRM.lookuplogicalname'."
                : $"Read '_{owner.LogicalName}_value@{FormattedValue}' instead.";
        }

        return $"Read '{owner.LogicalName}@{FormattedValue}' instead.";
    }

    private static bool IsValueName(string name, out string logicalName)
    {
        if (name.Length > "__value".Length && name.StartsWith('_') && name.EndsWith("_value", StringComparison.Ordinal))
        {
            logicalName = name[1..^"_value".Length];
            return true;
        }

        logicalName = name;
        return false;
    }

    // A converter on the property or on its type decides what the property can hold, so the type rules do not apply.
    private static bool HasConverter(PropertyInfo property)
        => property.IsDefined(typeof(JsonConverterAttribute), inherit: true)
            || Underlying(property.PropertyType).IsDefined(typeof(JsonConverterAttribute), inherit: false);

    private static Type Underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;
}
