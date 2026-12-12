using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Toren.Debugging.Models;

/// <summary>
/// A breakpoint hit count, written the way Visual Studio accepts it: "5", "== 5", ">= 5", "> 5",
/// "&lt;= 5", "&lt; 5" or "% 5". Hits are counted from 1.
/// </summary>
public sealed record DebugHitCondition(DebugHitConditionKind Kind, int Value)
{
    private static readonly (string Operator, DebugHitConditionKind Kind)[] Operators =
    [
        (">=", DebugHitConditionKind.GreaterOrEqual),
        ("<=", DebugHitConditionKind.LessOrEqual),
        ("==", DebugHitConditionKind.Equal),
        (">", DebugHitConditionKind.Greater),
        ("<", DebugHitConditionKind.Less),
        ("%", DebugHitConditionKind.Multiple),
        ("=", DebugHitConditionKind.Equal),
    ];

    public static bool TryParse(string? text, [NotNullWhen(true)] out DebugHitCondition? condition)
    {
        condition = null;
        var remaining = text?.Trim() ?? string.Empty;
        var kind = DebugHitConditionKind.Equal;
        foreach (var (op, operatorKind) in Operators)
        {
            if (remaining.StartsWith(op, StringComparison.Ordinal))
            {
                kind = operatorKind;
                remaining = remaining[op.Length..].Trim();
                break;
            }
        }

        if (!int.TryParse(remaining, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            || value <= 0)
        {
            return false;
        }

        condition = new DebugHitCondition(kind, value);
        return true;
    }

    public bool IsMet(int hitCount) => Kind switch
    {
        DebugHitConditionKind.Equal => hitCount == Value,
        DebugHitConditionKind.GreaterOrEqual => hitCount >= Value,
        DebugHitConditionKind.Greater => hitCount > Value,
        DebugHitConditionKind.LessOrEqual => hitCount <= Value,
        DebugHitConditionKind.Less => hitCount < Value,
        DebugHitConditionKind.Multiple => hitCount % Value == 0,
        _ => false,
    };
}
