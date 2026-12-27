// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
namespace Melvor.Calc.World;

/// <summary>
/// A quantity that changes between events: its value at the snapshot's time and its rate per hour. Its value
/// <c>h</c> hours later (before the next event) is <c>Value + Rate · h</c> (EVENT_WORLD_MODEL §4.2).
/// </summary>
public readonly record struct Flow(double Value, double Rate = 0)
{
    public static readonly Flow Zero = new(0);

    /// <summary>The value <paramref name="hours"/> after the snapshot's time, at this flow's rate.</summary>
    public double At(double hours) => Value + Rate * hours;

    /// <summary>
    /// Hours until the value reaches <paramref name="target"/>: 0 when it already has, infinity when the rate is
    /// 0 or points away from it.
    /// </summary>
    public double HoursTo(double target)
    {
        double gap = target - Value;
        if (gap == 0) return 0;
        if (Rate == 0 || Math.Sign(gap) != Math.Sign(Rate)) return double.PositiveInfinity;
        return gap / Rate;
    }

    public static implicit operator Flow(double value) => new(value);
}

/// <summary>A closed range [Min, Max] for a property read only within bounds (a known-unknown, §4.1).</summary>
public readonly record struct Interval(double Min, double Max)
{
    public static Interval Exact(double v) => new(v, v);

    public bool IsExact => Min == Max;

    public bool Contains(double v) => v >= Min && v <= Max;

    /// <summary>True when this range lies inside <paramref name="other"/> (equal counts).</summary>
    public bool Within(Interval other) => Min >= other.Min && Max <= other.Max;
}

/// <summary>
/// A snapshot value stored as a range. <see cref="WorldDiff"/> reports a change that only narrows the range as
/// information (<see cref="ChangeKind.Narrowed"/>), not as a change.
/// </summary>
public interface IKnownUnknown
{
    /// <summary>True when this value is a narrowing of <paramref name="before"/> (or equal to it).</summary>
    bool Narrows(object before);
}
