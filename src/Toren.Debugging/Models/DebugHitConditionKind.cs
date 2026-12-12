namespace Toren.Debugging.Models;

public enum DebugHitConditionKind
{
    /// <summary>"5" or "== 5": stop on exactly the 5th hit.</summary>
    Equal,

    /// <summary>">= 5": stop on the 5th hit and every hit after it.</summary>
    GreaterOrEqual,

    /// <summary>"> 5": stop from the 6th hit on.</summary>
    Greater,

    /// <summary>"&lt;= 5": stop on the first five hits.</summary>
    LessOrEqual,

    /// <summary>"&lt; 5": stop on the first four hits.</summary>
    Less,

    /// <summary>"% 5": stop on every 5th hit (5, 10, 15, ...).</summary>
    Multiple,
}
