using System.Linq.Expressions;

namespace Dataverse.Fluent.Builders.Expressions;

/// <summary>
/// Corrects comparisons whose C# meaning the translators would otherwise lose, because they look through the
/// conversions the compiler puts around a column. Run after <see cref="PartialEvaluator"/>, so the value side of a
/// comparison is a constant.
/// </summary>
internal sealed class ColumnComparisons : ExpressionVisitor
{
    public static Expression Rewrite(Expression expression) => new ColumnComparisons().Visit(expression);

    protected override Expression VisitBinary(BinaryExpression node)
    {
        if (node.NodeType is not (ExpressionType.Equal or ExpressionType.NotEqual
            or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual
            or ExpressionType.LessThan or ExpressionType.LessThanOrEqual))
        {
            return base.VisitBinary(node);
        }

        var left = Visit(node.Left);
        var right = Visit(node.Right);

        if (IsCharColumn(left))
            right = AsCharacter(right);
        else if (IsCharColumn(right))
            left = AsCharacter(left);

        // x.CreatedOn >= value and x.CreatedOn < value, with the value on either side.
        if (node.NodeType is ExpressionType.GreaterThanOrEqual or ExpressionType.LessThan)
            right = RoundUpToTheSecond(right);
        else if (node.NodeType is ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan)
            left = RoundUpToTheSecond(left);

        return node.Update(left, node.Conversion, right);
    }

    // Dataverse keeps date and time columns to the second and drops the fraction of a value it is given (checked
    // 2026-12-01: for a record created at 12:00:01, ge 12:00:01.500Z matches and lt 12:00:01.500Z does not). For ==,
    // > and <= that gives what C# gives for a column holding whole seconds. For >= and < it does not: 12:00:01 is
    // before 12:00:01.5. Both are right again with the value rounded up to the next second.
    private static Expression RoundUpToTheSecond(Expression value)
    {
        if (value is not ConstantExpression constant)
            return value;

        switch (constant.Value)
        {
            case DateTime date when date.Ticks % TimeSpan.TicksPerSecond != 0 && date <= DateTime.MaxValue.AddSeconds(-1):
                return Expression.Constant(date.AddTicks(TimeSpan.TicksPerSecond - (date.Ticks % TimeSpan.TicksPerSecond)), constant.Type);

            case DateTimeOffset date when date.Ticks % TimeSpan.TicksPerSecond != 0 && date <= DateTimeOffset.MaxValue.AddSeconds(-1):
                return Expression.Constant(date.AddTicks(TimeSpan.TicksPerSecond - (date.Ticks % TimeSpan.TicksPerSecond)), constant.Type);

            default:
                return value;
        }
    }

    // The translators look through a conversion around a column, which is right when it keeps the value (int to long,
    // int to int?, an enum to its number) and wrong when it does not: (int)x.Revenue == 5 is true for 5.7 in C#, and
    // revenue eq 5 is not.
    protected override Expression VisitUnary(UnaryExpression node)
    {
        if (node.NodeType is ExpressionType.Convert or ExpressionType.ConvertChecked
            && RecordMember.StripConversions(node) is not ConstantExpression
            && ChangesTheValue(node.Operand.Type, node.Type))
        {
            throw new NotSupportedException(
                $"'{node}' cannot be filtered: converting {CSharpTypeName.Of(node.Operand.Type)} to {CSharpTypeName.Of(node.Type)} " +
                "can change the value, and Dataverse compares the column as it is stored. Compare the column with a value of " +
                "its own type, or filter the results after reading them.");
        }

        return base.VisitUnary(node);
    }

    // The numeric conversions C# applies implicitly, which keep the value. Any other conversion between two numeric
    // types (decimal to int, long to int, double to float, double to decimal) can lose part of it.
    private static readonly Dictionary<Type, Type[]> Widening = new()
    {
        [typeof(sbyte)] = [typeof(short), typeof(int), typeof(long), typeof(float), typeof(double), typeof(decimal)],
        [typeof(byte)] = [typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(decimal)],
        [typeof(short)] = [typeof(int), typeof(long), typeof(float), typeof(double), typeof(decimal)],
        [typeof(ushort)] = [typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(decimal)],
        [typeof(int)] = [typeof(long), typeof(float), typeof(double), typeof(decimal)],
        [typeof(uint)] = [typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(decimal)],
        [typeof(long)] = [typeof(float), typeof(double), typeof(decimal)],
        [typeof(ulong)] = [typeof(float), typeof(double), typeof(decimal)],
        [typeof(char)] = [typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(decimal)],
        [typeof(float)] = [typeof(double)],
        [typeof(double)] = [],
        [typeof(decimal)] = [],
    };

    private static bool ChangesTheValue(Type from, Type to)
    {
        from = Numeric(from);
        to = Numeric(to);
        return from != to && Widening.TryGetValue(from, out var wider) && Widening.ContainsKey(to) && !wider.Contains(to);

        // The number a type holds: a nullable's value, an enum's underlying type.
        static Type Numeric(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            return type.IsEnum ? Enum.GetUnderlyingType(type) : type;
        }
    }

    // A char column: C# compares characters as numbers, so x.Initial == 'A' arrives as (int)x.Initial == 65.
    private static bool IsCharColumn(Expression expression)
    {
        var inner = RecordMember.StripConversions(expression);
        return inner is not ConstantExpression && inner != expression
            && (Nullable.GetUnderlyingType(inner.Type) ?? inner.Type) == typeof(char);
    }

    // The character a number stands for, kept behind a conversion to the comparison's type. The translators look
    // through the conversion and write the character as text ('A'); the number would be compared with the column's text.
    private static Expression AsCharacter(Expression value)
    {
        if (value is ConstantExpression { Value: not null } constant
            && (Nullable.GetUnderlyingType(constant.Type) ?? constant.Type) == typeof(int)
            && (int)constant.Value is >= char.MinValue and <= char.MaxValue)
        {
            return Expression.Convert(Expression.Constant((char)(int)constant.Value), constant.Type);
        }

        return value;
    }
}
