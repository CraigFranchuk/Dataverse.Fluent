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
        ArgumentException.ThrowIfNullOrWhiteSpace(alias);
        if (!alias.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            throw new ArgumentException($"'{alias}' is not an alias: use letters, digits and underscores.", nameof(alias));

        _link.Alias = alias;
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
    public List<string> Filters { get; } = [];
    public List<FetchLink> Links { get; } = [];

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

    public void Write(XmlWriter writer)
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

        if (Filters.Count > 0)
        {
            writer.WriteStartElement("filter");
            writer.WriteAttributeString("type", "and");
            foreach (var filter in Filters)
                writer.WriteRaw(filter);
            writer.WriteEndElement();
        }

        foreach (var link in Links)
            link.Write(writer);

        writer.WriteEndElement();
    }
}
