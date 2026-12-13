using System.Linq.Expressions;
using System.Xml;
using Dataverse.Fluent.Builders.Expressions;

namespace Dataverse.Fluent.Builders;

/// <summary>How a FetchXML <c>link-entity</c> joins the linked table (<c>link-type</c>).</summary>
public enum FetchLinkType
{
    /// <summary>Only rows that have a matching linked row (<c>link-type="inner"</c>). The default.</summary>
    Inner,

    /// <summary>Every row, with the linked row's values when there is one (<c>link-type="outer"</c>).</summary>
    Outer
}

/// <summary>
/// Configures one <c>link-entity</c> of a <see cref="FetchBuilder{T}"/> query: the join type, an alias, the linked
/// table's attributes and filters, and links from the linked table to further ones.
/// </summary>
/// <typeparam name="TLinked">The linked table's model.</typeparam>
public sealed class FetchLinkBuilder<TLinked>
{
    private readonly FetchLink _link;

    internal FetchLinkBuilder(FetchLink link)
    {
        _link = link;
    }

    /// <summary>Sets how the linked table is joined. Without this call the join is <see cref="FetchLinkType.Inner"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="type"/> is not a defined value.</exception>
    public FetchLinkBuilder<TLinked> LinkType(FetchLinkType type)
    {
        if (!Enum.IsDefined(type))
            throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown link type.");

        _link.LinkType = type;
        return this;
    }

    /// <summary>
    /// Names the link. An attribute read from the linked table comes back as <c>{alias}.{attribute}</c>, so the result
    /// type reads it with a property mapped to that name, such as <c>[JsonPropertyName("employer.name")]</c>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="alias"/> is empty, or has a character other than a letter,
    /// a digit or an underscore.</exception>
    public FetchLinkBuilder<TLinked> Alias(string alias)
    {
        _link.Alias = FetchAggregate.ValidateAlias(alias, nameof(alias));
        return this;
    }

    /// <summary>
    /// Adds an attribute (column) of the linked table to the result. The link needs an <see cref="Alias"/>: the value
    /// comes back as <c>{alias}.{attribute}</c>.
    /// </summary>
    /// <param name="selector">Expression selecting the property to include.</param>
    public FetchLinkBuilder<TLinked> AddAttribute<TProperty>(Expression<Func<TLinked, TProperty>> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);

        _link.AddAttribute(EntityTypeMetadata.GetLogicalName(MemberPathExtractor.GetColumn(selector)));
        return this;
    }

    /// <summary>Adds several attributes of the linked table using a projection expression.</summary>
    /// <param name="selector">Expression selecting multiple properties (e.g., a => new { a.Name, a.AccountNumber }).</param>
    public FetchLinkBuilder<TLinked> AddAttributes<TProjection>(Expression<Func<TLinked, TProjection>> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);

        foreach (var column in MemberPathExtractor.GetColumns(selector))
            _link.AddAttribute(EntityTypeMetadata.GetLogicalName(column));
        return this;
    }

    /// <summary>
    /// Adds a filter condition on the linked table. Repeated calls are combined with <c>and</c>; write <c>||</c>
    /// inside one predicate for <c>or</c>.
    /// </summary>
    /// <param name="predicate">Expression defining the filter condition.</param>
    public FetchLinkBuilder<TLinked> AddFilter(Expression<Func<TLinked, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);

        var filterXml = new FetchXmlFilterVisitor().ToFetchXmlFilter(predicate);
        if (!string.IsNullOrWhiteSpace(filterXml))
            _link.Filters.Add(filterXml);
        return this;
    }

    /// <summary>
    /// Counts the rows of the linked table (<c>aggregate="count"</c>), and makes the query an aggregate. The count comes back under
    /// <paramref name="alias"/>, read by a property of the result type mapped to that name.
    /// </summary>
    /// <param name="selector">A column every row has, such as the primary key.</param>
    /// <param name="alias">The name of the result: letters, digits and underscores. Left out, it is the method's name in
    /// lowercase (<c>"count"</c>); give one when the query has the same function twice.</param>
    public FetchLinkBuilder<TLinked> Count<TProperty>(Expression<Func<TLinked, TProperty>> selector, string? alias = null)
        => AddAggregate(FetchAggregate.Of(selector, alias, "count"));

    /// <summary>
    /// Counts the rows of the linked table that have a value in the column (<c>aggregate="countcolumn"</c>), or its different
    /// values with <paramref name="distinct"/>.
    /// </summary>
    /// <param name="selector">The column to count.</param>
    /// <param name="alias">The name of the result: letters, digits and underscores.</param>
    /// <param name="distinct">Whether to count each different value once.</param>
    public FetchLinkBuilder<TLinked> CountColumn<TProperty>(Expression<Func<TLinked, TProperty>> selector, string? alias = null, bool distinct = false)
        => AddAggregate(FetchAggregate.Of(selector, alias, "countcolumn", distinct));

    /// <summary>Sums a column of the linked table (<c>aggregate="sum"</c>).</summary>
    /// <param name="selector">The column to sum.</param>
    /// <param name="alias">The name of the result: letters, digits and underscores. Left out, it is the method's name in
    /// lowercase (<c>"sum"</c>); give one when the query has the same function twice.</param>
    public FetchLinkBuilder<TLinked> Sum<TProperty>(Expression<Func<TLinked, TProperty>> selector, string? alias = null)
        => AddAggregate(FetchAggregate.Of(selector, alias, "sum"));

    /// <summary>Averages a column of the linked table (<c>aggregate="avg"</c>).</summary>
    /// <param name="selector">The column to average.</param>
    /// <param name="alias">The name of the result: letters, digits and underscores. Left out, it is the method's name in
    /// lowercase (<c>"average"</c>); give one when the query has the same function twice.</param>
    public FetchLinkBuilder<TLinked> Average<TProperty>(Expression<Func<TLinked, TProperty>> selector, string? alias = null)
        => AddAggregate(FetchAggregate.Of(selector, alias, "avg"));

    /// <summary>Takes the smallest value of a column of the linked table (<c>aggregate="min"</c>).</summary>
    /// <param name="selector">The column.</param>
    /// <param name="alias">The name of the result: letters, digits and underscores. Left out, it is the method's name in
    /// lowercase (<c>"min"</c>); give one when the query has the same function twice.</param>
    public FetchLinkBuilder<TLinked> Min<TProperty>(Expression<Func<TLinked, TProperty>> selector, string? alias = null)
        => AddAggregate(FetchAggregate.Of(selector, alias, "min"));

    /// <summary>Takes the largest value of a column of the linked table (<c>aggregate="max"</c>).</summary>
    /// <param name="selector">The column.</param>
    /// <param name="alias">The name of the result: letters, digits and underscores. Left out, it is the method's name in
    /// lowercase (<c>"max"</c>); give one when the query has the same function twice.</param>
    public FetchLinkBuilder<TLinked> Max<TProperty>(Expression<Func<TLinked, TProperty>> selector, string? alias = null)
        => AddAggregate(FetchAggregate.Of(selector, alias, "max"));

    /// <summary>
    /// Groups the aggregates by a column of the linked table (<c>groupby="true"</c>): one row per value, which comes back under
    /// <paramref name="alias"/>.
    /// </summary>
    /// <param name="selector">The column to group by.</param>
    /// <param name="alias">The name of the result: letters, digits and underscores.</param>
    public FetchLinkBuilder<TLinked> GroupBy<TProperty>(Expression<Func<TLinked, TProperty>> selector, string alias)
        => AddAggregate(FetchAggregate.Group(selector, alias));

    /// <summary>
    /// Groups the aggregates by a part of a date column of the linked table (<c>groupby="true"</c> with <c>dategrouping</c>): one row
    /// per month, year and so on. The part comes back under <paramref name="alias"/>: a number, except a fiscal
    /// period, which is text such as <c>"2026-04"</c> (checked 2026-12-09).
    /// </summary>
    /// <param name="selector">The date column to group by.</param>
    /// <param name="dateGrouping">The part of the date.</param>
    /// <param name="alias">The name of the result: letters, digits and underscores.</param>
    public FetchLinkBuilder<TLinked> GroupBy<TProperty>(Expression<Func<TLinked, TProperty>> selector, FetchDateGrouping dateGrouping, string alias)
        => AddAggregate(FetchAggregate.Group(selector, alias, dateGrouping));

    private FetchLinkBuilder<TLinked> AddAggregate(FetchAggregate aggregate)
    {
        _link.Aggregates.Add(aggregate);
        return this;
    }

    /// <inheritdoc cref="FetchBuilder{T}.AddLink{TProperty, TLinked, TLinkedProperty}(Expression{Func{T, TProperty}}, Expression{Func{TLinked, TLinkedProperty}}, Action{FetchLinkBuilder{TLinked}}?)"/>
    public FetchLinkBuilder<TLinked> AddLink<TProperty, TNested, TNestedProperty>(
        Expression<Func<TLinked, TProperty>> to,
        Expression<Func<TNested, TNestedProperty>> from,
        Action<FetchLinkBuilder<TNested>>? configure = null)
    {
        _link.Links.Add(FetchLink.Create(to, from, configure));
        return this;
    }
}

/// <summary>One <c>link-entity</c> element and what it holds.</summary>
internal sealed class FetchLink(string entityLogicalName, string from, string to)
{
    private readonly List<string> _attributes = [];

    public FetchLinkType LinkType { get; set; }
    public string? Alias { get; set; }
    public string EntityLogicalName => entityLogicalName;
    public List<string> Filters { get; } = [];
    public List<FetchAggregate> Aggregates { get; } = [];
    public List<FetchLink> Links { get; } = [];
    public bool HasAttributes => _attributes.Count > 0;

    public void AddAttribute(string name)
    {
        if (!_attributes.Contains(name))
            _attributes.Add(name);
    }

    /// <summary>
    /// A link from <paramref name="to"/>, a column of the table that holds the link, to <paramref name="from"/>, a
    /// column of the linked table.
    /// </summary>
    public static FetchLink Create<TParent, TProperty, TLinked, TLinkedProperty>(
        Expression<Func<TParent, TProperty>> to,
        Expression<Func<TLinked, TLinkedProperty>> from,
        Action<FetchLinkBuilder<TLinked>>? configure)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(from);

        // A table's logical name is all lowercase; it cannot be derived from the entity set name.
        var link = new FetchLink(
            AttributeNameResolver.ResolveEntityLogicalName(typeof(TLinked)) ?? typeof(TLinked).Name.ToLowerInvariant(),
            EntityTypeMetadata.GetLogicalName(MemberPathExtractor.GetColumn(from)),
            EntityTypeMetadata.GetLogicalName(MemberPathExtractor.GetColumn(to)));

        configure?.Invoke(new FetchLinkBuilder<TLinked>(link));
        return link;
    }

    public static void WriteAliasOrder(XmlWriter writer, (string Alias, bool Descending) order)
    {
        writer.WriteStartElement("order");
        writer.WriteAttributeString("alias", order.Alias);
        if (order.Descending)
            writer.WriteAttributeString("descending", "true");
        writer.WriteEndElement();
    }

    /// <summary>Writes the link, with the orders by alias that name an aggregate or a group of this link.</summary>
    public void Write(XmlWriter writer, IReadOnlyList<(string Alias, bool Descending)> aliasOrders)
    {
        // Without an alias Dataverse names the link itself, and the values would come back under a name no property
        // of the result type reads.
        if (_attributes.Count > 0 && Alias is null)
        {
            throw new InvalidOperationException(
                $"The link to '{entityLogicalName}' reads attributes but has no alias. Call Alias(\"name\") in the link: " +
                "its attributes come back as {alias}.{attribute}.");
        }

        writer.WriteStartElement("link-entity");
        writer.WriteAttributeString("name", entityLogicalName);
        writer.WriteAttributeString("from", from);
        writer.WriteAttributeString("to", to);
        writer.WriteAttributeString("link-type", LinkType == FetchLinkType.Outer ? "outer" : "inner");
        if (Alias is not null)
            writer.WriteAttributeString("alias", Alias);

        foreach (var attribute in _attributes)
        {
            writer.WriteStartElement("attribute");
            writer.WriteAttributeString("name", attribute);
            writer.WriteEndElement();
        }

        foreach (var aggregate in Aggregates)
            aggregate.Write(writer);

        if (Filters.Count > 0)
        {
            writer.WriteStartElement("filter");
            writer.WriteAttributeString("type", "and");
            foreach (var filter in Filters)
                writer.WriteRaw(filter);
            writer.WriteEndElement();
        }

        foreach (var order in aliasOrders.Where(o => Aggregates.Exists(a => a.Alias == o.Alias)))
            WriteAliasOrder(writer, order);

        foreach (var link in Links)
            link.Write(writer, aliasOrders);

        writer.WriteEndElement();
    }
}
