using System.Linq.Expressions;
using Dataverse.Fluent.Builders.Expressions;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Fluent builder for configuring an OData $expand clause with nested query options.
/// Supports $select, $filter, $orderby, and $top within the expansion.
/// </summary>
/// <typeparam name="TParent">The parent entity type that owns the navigation property.</typeparam>
/// <typeparam name="TRelated">The related entity type being expanded.</typeparam>
public sealed class ExpandBuilder<TParent, TRelated>
{
    private readonly string _navigationProperty;
    private readonly List<string> _selectProperties = [];
    private readonly List<string> _filters = [];
    private readonly List<string> _orderBy = [];
    private int? _top;

    internal ExpandBuilder(string navigationProperty)
    {
        _navigationProperty = navigationProperty;
    }

    /// <summary>
    /// Adds columns to the expansion's $select using raw property names. Repeated calls add to the columns already
    /// selected; a column selected twice is sent once.
    /// </summary>
    public ExpandBuilder<TParent, TRelated> Select(params string[] properties)
    {
        if (properties?.Length > 0)
        {
            ODataQueryOptions.AddSelect(_selectProperties, properties);
        }
        return this;
    }

    /// <summary>
    /// Adds columns to the expansion's $select using a lambda expression. Repeated calls add to the columns already
    /// selected; a column selected twice is sent once.
    /// </summary>
    public ExpandBuilder<TParent, TRelated> Select<TProjection>(Expression<Func<TRelated, TProjection>> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);

        ODataQueryOptions.AddSelect(_selectProperties, MemberPathExtractor.GetColumnNames(selector));
        return this;
    }

    /// <summary>
    /// Adds $filter to the expansion using a raw OData filter string. Repeated calls are combined with <c>and</c>.
    /// </summary>
    public ExpandBuilder<TParent, TRelated> Where(string filter)
    {
        if (!string.IsNullOrWhiteSpace(filter))
        {
            _filters.Add(filter);
        }
        return this;
    }

    /// <summary>
    /// Adds $filter to the expansion using a lambda expression. Repeated calls are combined with <c>and</c>.
    /// </summary>
    public ExpandBuilder<TParent, TRelated> Where(Expression<Func<TRelated, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);

        var visitor = new ODataExpressionVisitor();
        var odataFilter = visitor.ToODataFilter(predicate);

        if (!string.IsNullOrWhiteSpace(odataFilter))
        {
            _filters.Add(odataFilter);
        }
        return this;
    }

    /// <summary>
    /// Adds sort keys to the expansion's $orderby using a raw OData orderby string. Repeated calls add keys after the
    /// earlier ones; a key given twice is sent once.
    /// </summary>
    /// <exception cref="ArgumentException">A column is already sorted in the other direction.</exception>
    public ExpandBuilder<TParent, TRelated> OrderBy(string orderBy)
    {
        if (!string.IsNullOrWhiteSpace(orderBy))
        {
            ODataQueryOptions.AddOrderBy(_orderBy, [orderBy]);
        }
        return this;
    }

    /// <summary>
    /// Adds sort keys to the expansion's $orderby using a lambda expression. Repeated calls add keys after the earlier
    /// ones; a key given twice is sent once.
    /// </summary>
    /// <exception cref="ArgumentException">A column is already sorted in the other direction.</exception>
    public ExpandBuilder<TParent, TRelated> OrderBy<TKey>(Expression<Func<TRelated, TKey>> keySelector, bool descending = false)
    {
        ArgumentNullException.ThrowIfNull(keySelector);

        var direction = descending ? " desc" : " asc";
        ODataQueryOptions.AddOrderBy(_orderBy, MemberPathExtractor.GetColumnNames(keySelector).Select(p => p + direction));
        return this;
    }

    /// <summary>
    /// Adds $top to the expansion.
    /// </summary>
    public ExpandBuilder<TParent, TRelated> Top(int top)
    {
        _top = top > 0 ? top : throw new ArgumentOutOfRangeException(nameof(top));
        return this;
    }

    /// <summary>
    /// Builds the expand clause string (e.g., "contact_customer_accounts($select=firstname,lastname;$top=5)").
    /// </summary>
    internal string Build()
    {
        var nestedOptions = new List<string>();

        if (_selectProperties.Count > 0)
        {
            nestedOptions.Add($"$select={string.Join(",", _selectProperties)}");
        }

        if (ODataQueryOptions.CombineFilters(_filters) is { } filter)
        {
            nestedOptions.Add($"$filter={filter}");
        }

        if (_orderBy.Count > 0)
        {
            nestedOptions.Add($"$orderby={string.Join(",", _orderBy)}");
        }

        if (_top.HasValue)
        {
            nestedOptions.Add($"$top={_top.Value}");
        }

        if (nestedOptions.Count > 0)
        {
            return $"{_navigationProperty}({string.Join(";", nestedOptions)})";
        }

        return _navigationProperty;
    }
}
