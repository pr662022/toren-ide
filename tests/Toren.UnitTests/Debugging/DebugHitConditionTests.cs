using NUnit.Framework;
using Toren.Debugging.Models;

namespace Toren.UnitTests.Debugging;

[TestFixture]
public sealed class DebugHitConditionTests
{
    [TestCase("5", 4, false)]
    [TestCase("5", 5, true)]
    [TestCase("5", 6, false)]
    [TestCase("== 5", 5, true)]
    [TestCase("=5", 5, true)]
    [TestCase(">= 3", 2, false)]
    [TestCase(">= 3", 3, true)]
    [TestCase(">= 3", 9, true)]
    [TestCase("> 3", 3, false)]
    [TestCase("> 3", 4, true)]
    [TestCase("<= 2", 2, true)]
    [TestCase("<= 2", 3, false)]
    [TestCase("< 2", 1, true)]
    [TestCase("< 2", 2, false)]
    [TestCase("% 4", 4, true)]
    [TestCase("%4", 8, true)]
    [TestCase("% 4", 6, false)]
    [TestCase("  >=  10  ", 10, true)]
    public void ParsedConditionDecidesWhetherAHitStops(string text, int hitCount, bool expected)
    {
        Assert.That(DebugHitCondition.TryParse(text, out var condition), Is.True);
        Assert.That(condition!.IsMet(hitCount), Is.EqualTo(expected));
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase(null)]
    [TestCase("abc")]
    [TestCase("0")]
    [TestCase("% 0")]
    [TestCase("-3")]
    [TestCase(">= x")]
    [TestCase("5 times")]
    public void InvalidTextIsRejected(string? text)
    {
        Assert.That(DebugHitCondition.TryParse(text, out _), Is.False);
    }
}
