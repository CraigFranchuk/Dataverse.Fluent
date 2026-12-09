using System.Linq.Expressions;
using System.Xml;
using Dataverse.Fluent.Builders.Expressions;

namespace Dataverse.Fluent.Builders;

/// <summary>The part of a date a FetchXML aggregate groups by (<c>dategrouping</c>).</summary>
public enum FetchDateGrouping
{
    /// <summary>The day of the month (<c>dategrouping="day"</c>).</summary>
    Day,

    /// <summary>The week of the year (<c>dategrouping="week"</c>).</summary>
    Week,

    /// <summary>The month of the year (<c>dategrouping="month"</c>).</summary>
    Month,

    /// <summary>The quarter of the year (<c>dategrouping="quarter"</c>).</summary>
    Quarter,

    /// <summary>The year (<c>dategrouping="year"</c>).</summary>
    Year,

    /// <summary>The fiscal period (<c>dategrouping="fiscal-period"</c>).</summary>
    FiscalPeriod,

    /// <summary>The fiscal year (<c>dategrouping="fiscal-year"</c>).</summary>
    FiscalYear
}

/// <summary>
/// One <c>&lt;attribute&gt;</c> of an aggregate query: an aggregate function over a column, or a column to group by.
/// </summary>
internal sealed record FetchAggregate(string Attribute, string Alias, string? Function, bool Distinct, FetchDateGrouping? DateGrouping)
{
    /// <summary>An aggregate function (<c>count</c>, <c>sum</c>, ...) over the column the selector names.</summary>
    /// <remarks>Without an alias the result is named after the builder's method: count, countcolumn, sum, average, min, max.</remarks>
    public static FetchAggregate Of(LambdaExpression selector, string? alias, string function, bool distinct = false)
        => new(Column(selector), ValidateAlias(alias ?? (function == "avg" ? "average" : function)), function, distinct, null);

    /// <summary>A group over the column the selector names, or over a part of its date.</summary>
    public static FetchAggregate Group(LambdaExpression selector, string alias, FetchDateGrouping? dateGrouping = null)
    {
        if (dateGrouping is { } grouping && !Enum.IsDefined(grouping))
            throw new ArgumentOutOfRangeException(nameof(dateGrouping), grouping, "Unknown date grouping.");

        return new(Column(selector), ValidateAlias(alias), null, false, dateGrouping);
    }

    /// <summary>Checks an alias: letters, digits and underscores.</summary>
    /// <exception cref="ArgumentException">The alias is empty, or has another character.</exception>
    public static string ValidateAlias(string alias, string paramName = "alias")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(alias, paramName);
        if (!alias.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            throw new ArgumentException($"'{alias}' is not an alias: use letters, digits and underscores.", paramName);

        return alias;
    }

    private static string Column(LambdaExpression selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return EntityTypeMetadata.GetLogicalName(MemberPathExtractor.GetColumn(selector));
    }

    public void Write(XmlWriter writer)
    {
        writer.WriteStartElement("attribute");
        writer.WriteAttributeString("name", Attribute);
        if (Function is null)
        {
            writer.WriteAttributeString("groupby", "true");
            if (DateGrouping is { } grouping)
                writer.WriteAttributeString("dategrouping", DateGroupingName(grouping));
        }
        else
        {
            writer.WriteAttributeString("aggregate", Function);
            if (Distinct)
                writer.WriteAttributeString("distinct", "true");
        }

        writer.WriteAttributeString("alias", Alias);
        writer.WriteEndElement();
    }

    private static string DateGroupingName(FetchDateGrouping grouping) => grouping switch
    {
        FetchDateGrouping.Day => "day",
        FetchDateGrouping.Week => "week",
        FetchDateGrouping.Month => "month",
        FetchDateGrouping.Quarter => "quarter",
        FetchDateGrouping.Year => "year",
        FetchDateGrouping.FiscalPeriod => "fiscal-period",
        _ => "fiscal-year"
    };
}
