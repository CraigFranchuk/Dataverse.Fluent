using System.Linq.Expressions;
using System.Reflection;

namespace Dataverse.Fluent.Builders.Expressions;

/// <summary>
/// Replaces every subtree of an expression that does not depend on a lambda parameter with a constant
/// holding its value, so the translators only ever see columns, literals and operators.
/// <c>x =&gt; x.CreatedOn &gt; DateTime.UtcNow.AddDays(-7)</c> becomes <c>x =&gt; x.CreatedOn &gt; [constant]</c>.
/// </summary>
internal static class PartialEvaluator
{
    /// <summary>
    /// Returns <paramref name="expression"/> with its parameter-independent subtrees evaluated.
    /// </summary>
    public static Expression Evaluate(Expression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var candidates = new Nominator().Nominate(expression);
        return candidates.Count == 0 ? expression : new SubtreeEvaluator(candidates).Visit(expression)!;
    }

    /// <summary>
    /// Evaluates an expression that does not depend on a lambda parameter. Constants, closure and static
    /// member chains, conversions and array initializers are read by walking the tree; any other shape is
    /// compiled.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Computing the value failed. The message names the expression, and the inner exception is the failure itself.
    /// </exception>
    public static object? EvaluateValue(Expression expression)
    {
        try
        {
            return EvaluateCore(expression);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Reflection wraps what a getter throws; the caller wants the getter's own exception.
            var cause = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
            throw new InvalidOperationException(
                $"The value of '{expression}' in the expression could not be computed: {cause.Message}", cause);
        }
    }

    private static object? EvaluateCore(Expression expression)
    {
        switch (expression)
        {
            case ConstantExpression constant:
                return constant.Value;

            case MemberExpression member when TryEvaluateMemberChain(member, out var value):
                return value;

            case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert
                when IsIdentityLikeConversion(convert):
                var converted = EvaluateCore(convert.Operand);
                // (int)nullable with no value: the cast throws, and null cannot be a constant of a value type.
                if (converted is null && convert.Type.IsValueType && Nullable.GetUnderlyingType(convert.Type) is null)
                    throw new InvalidOperationException("Nullable object must have a value.");
                return converted;

            case NewArrayExpression { NodeType: ExpressionType.NewArrayInit } newArray:
                var array = Array.CreateInstance(newArray.Type.GetElementType()!, newArray.Expressions.Count);
                for (var i = 0; i < newArray.Expressions.Count; i++)
                    array.SetValue(EvaluateCore(newArray.Expressions[i]), i);
                return array;

            // On .NET 10+, MemoryExtensions.Contains wraps the source array in ReadOnlySpan<T>.op_Implicit(T[]).
            // A span cannot be boxed, so the wrapped collection is returned instead.
            case MethodCallExpression { Method.Name: "op_Implicit", Arguments.Count: 1 } spanConversion
                when spanConversion.Type.IsByRefLike:
                return EvaluateCore(spanConversion.Arguments[0]);

            default:
                return Compile(expression);
        }
    }

    // Boxing, unboxing-free reference conversions and nullable wrapping keep the boxed value as it is.
    // Numeric and user-defined conversions change the value and are compiled.
    private static bool IsIdentityLikeConversion(UnaryExpression convert)
    {
        if (convert.Method != null)
            return false;

        var from = Nullable.GetUnderlyingType(convert.Operand.Type) ?? convert.Operand.Type;
        var to = Nullable.GetUnderlyingType(convert.Type) ?? convert.Type;
        return from == to || (!from.IsValueType && !to.IsValueType) || (from.IsValueType && to == typeof(object));
    }

    private static bool TryEvaluateMemberChain(MemberExpression node, out object? value)
    {
        var chain = new Stack<MemberInfo>();
        Expression? current = node;
        while (current is MemberExpression member)
        {
            chain.Push(member.Member);
            current = member.Expression;
        }

        // A null root is a static member; otherwise the root must be a constant (a closure instance).
        if (current is not (null or ConstantExpression))
        {
            value = null;
            return false;
        }

        value = (current as ConstantExpression)?.Value;
        var isRoot = current is null;
        while (chain.Count > 0)
        {
            var next = chain.Pop();
            if (value is null && !isRoot && !IsStatic(next))
            {
                // A boxed Nullable<T> with no value is null: HasValue is false, and Value throws as it does in C#.
                if (Nullable.GetUnderlyingType(next.DeclaringType!) != null)
                {
                    if (next.Name == nameof(Nullable<int>.HasValue))
                    {
                        value = false;
                        continue;
                    }

                    throw new InvalidOperationException("Nullable object must have a value.");
                }

                // Reflection reports "Non-static method requires a target", which does not say what was null.
                throw new InvalidOperationException($"{next.DeclaringType!.Name}.{next.Name} was read from a null reference.");
            }

            isRoot = false;
            value = next switch
            {
                FieldInfo field => field.GetValue(value),
                PropertyInfo property => property.GetValue(value),
                var other => throw new NotSupportedException($"Member type '{other.MemberType}' is not supported.")
            };
        }

        return true;
    }

    private static bool IsStatic(MemberInfo member) => member switch
    {
        FieldInfo field => field.IsStatic,
        PropertyInfo property => property.GetMethod?.IsStatic ?? false,
        _ => false,
    };

    private static object? Compile(Expression expression)
    {
        try
        {
            return Expression.Lambda(expression).Compile(preferInterpretation: true).DynamicInvoke();
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    /// <summary>
    /// Whether <paramref name="expression"/> reads the record, that is, refers to a lambda parameter. Such an
    /// expression has no value until a record is given, so it cannot be evaluated.
    /// </summary>
    public static bool DependsOnRecord(Expression expression)
    {
        var finder = new ParameterFinder();
        finder.Visit(expression);
        return finder.Found;
    }

    private sealed class ParameterFinder : ExpressionVisitor
    {
        public bool Found { get; private set; }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            Found = true;
            return node;
        }
    }

    private static bool CanBeEvaluated(Expression expression)
    {
        if (expression.NodeType is ExpressionType.Parameter or ExpressionType.Lambda or ExpressionType.Quote)
            return false;

        // By-ref-like values (spans) cannot be boxed into a constant.
        if (expression.Type == typeof(void) || expression.Type.IsByRefLike)
            return false;

        // Query-function markers are translated, never invoked.
        return expression is not MethodCallExpression call || call.Method.DeclaringType != typeof(DataverseFunctions);
    }

    // Finds the maximal subtrees that do not reference a parameter.
    private sealed class Nominator : ExpressionVisitor
    {
        private readonly HashSet<Expression> _candidates = [];
        private bool _cannotBeEvaluated;

        public HashSet<Expression> Nominate(Expression expression)
        {
            Visit(expression);
            return _candidates;
        }

        public override Expression? Visit(Expression? node)
        {
            if (node is null)
                return null;

            var saved = _cannotBeEvaluated;
            _cannotBeEvaluated = false;
            base.Visit(node);

            if (!_cannotBeEvaluated)
            {
                if (CanBeEvaluated(node))
                    _candidates.Add(node);
                else
                    _cannotBeEvaluated = true;
            }

            _cannotBeEvaluated |= saved;
            return node;
        }
    }

    private sealed class SubtreeEvaluator(HashSet<Expression> candidates) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node)
        {
            if (node is null)
                return null;

            if (!candidates.Contains(node))
                return base.Visit(node);

            return node is ConstantExpression ? node : Expression.Constant(EvaluateValue(node), node.Type);
        }

        // a && b and a || b evaluate b only when a does not decide the result, as C# does, so a guard such as
        // filter != null && x.Name == filter.Name does not read filter.Name when filter is null.
        protected override Expression VisitBinary(BinaryExpression node)
        {
            if (node.NodeType is not (ExpressionType.AndAlso or ExpressionType.OrElse) || node.Type != typeof(bool))
                return base.VisitBinary(node);

            var left = Visit(node.Left)!;
            if (left is ConstantExpression { Value: bool decided } && decided == (node.NodeType == ExpressionType.OrElse))
                return left;

            return node.Update(left, node.Conversion, Visit(node.Right)!);
        }

        // condition ? a : b with a condition that does not depend on the record is the branch it selects; the other
        // branch is not evaluated.
        protected override Expression VisitConditional(ConditionalExpression node)
        {
            var test = Visit(node.Test)!;
            if (test is ConstantExpression { Value: bool chosen })
                return Visit(chosen ? node.IfTrue : node.IfFalse)!;

            return node.Update(test, Visit(node.IfTrue)!, Visit(node.IfFalse)!);
        }
    }
}
