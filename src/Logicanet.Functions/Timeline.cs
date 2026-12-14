// Copyright 2026 Google LLC
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.
//
// Ported to C# for Logicanet from examples/extensions/timeline.py; changed from the original.

using System.Globalization;

namespace Logicanet.Functions;

/// <summary>An element of a pulse or a timeline: Logica's <c>arg -&gt; value</c>, DuckDB's
/// <c>STRUCT(arg DOUBLE, value DOUBLE)</c>. In a pulse, a change of <c>Value</c> at <c>Arg</c>; in a timeline, the
/// interval from <c>Arg</c> to <c>Value</c>.</summary>
public readonly record struct KeyValue(double Arg, double Value);

/// <summary>
/// The reference's timeline extension (<c>examples/extensions/timeline.py</c>): a timeline is a list of intervals
/// <c>start -&gt; end</c>, a pulse a list of changes <c>at -&gt; delta</c>. Union and intersection go through pulses:
/// every interval is <c>+1</c> at its start and <c>-1</c> at its end, and the union is where the running sum is at
/// least 1, the intersection where it is 2. Sorts are stable, as Python's and the C++'s <c>std::stable_sort</c>.
/// </summary>
public static class Timeline
{
    /// <summary><c>PulseAdd(a, b)</c>: the two pulses merged by position, the changes at the same position
    /// added. Also the semigroup of the aggregate <c>PulseAdd=</c>.</summary>
    public static List<KeyValue> PulseAdd(IReadOnlyList<KeyValue> a, IReadOnlyList<KeyValue> b) => MergePulses(a, b);

    /// <summary><c>PulseMult(a, s)</c>: every change times <paramref name="s"/>.</summary>
    public static List<KeyValue> PulseMult(IReadOnlyList<KeyValue> a, double s)
    {
        ArgumentNullException.ThrowIfNull(a);
        var result = new List<KeyValue>(a.Count);
        foreach (KeyValue e in a)
        {
            result.Add(new KeyValue(e.Arg, e.Value * s));
        }

        return result;
    }

    /// <summary><c>PulseSum(a)</c>: the running sum of the changes, by position.</summary>
    public static List<KeyValue> PulseSum(IReadOnlyList<KeyValue> a)
    {
        var result = new List<KeyValue>(a.Count);
        double sum = 0.0;
        foreach (KeyValue e in SortedByArg(a))
        {
            sum += e.Value;
            result.Add(new KeyValue(e.Arg, sum));
        }

        return result;
    }

    /// <summary><c>Threshold(a, threshold)</c>: a pulse of <c>+1</c> where the running sum of <paramref name="a"/>
    /// rises to <paramref name="threshold"/> or above and <c>-1</c> where it falls below.</summary>
    public static List<KeyValue> Threshold(IReadOnlyList<KeyValue> a, double threshold)
    {
        var result = new List<KeyValue>();
        double sum = 0.0;
        bool above = false;
        foreach (KeyValue e in SortedByArg(a))
        {
            bool wasAbove = above;
            sum += e.Value;
            above = sum >= threshold;
            if (above && !wasAbove)
            {
                result.Add(new KeyValue(e.Arg, 1.0));
            }
            else if (!above && wasAbove)
            {
                result.Add(new KeyValue(e.Arg, -1.0));
            }
        }

        return result;
    }

    /// <summary><c>TimelineUnion(a, b)</c>: where <paramref name="a"/> or <paramref name="b"/> has an
    /// interval.</summary>
    public static List<KeyValue> TimelineUnion(IReadOnlyList<KeyValue> a, IReadOnlyList<KeyValue> b) =>
        PulseToTimeline(Threshold(MergePulses(TimelineToPulse(a), TimelineToPulse(b)), 1.0));

    /// <summary><c>TimelineIntersect(a, b)</c>: where both have an interval. Also the semigroup of the aggregate
    /// <c>TimelineIntersectAgg=</c>.</summary>
    public static List<KeyValue> TimelineIntersect(IReadOnlyList<KeyValue> a, IReadOnlyList<KeyValue> b) =>
        PulseToTimeline(Threshold(MergePulses(TimelineToPulse(a), TimelineToPulse(b)), 2.0));

    /// <summary><c>TimelineRender(a)</c>: <c>1-&gt;3, 7-&gt;10</c>, each number as C++'s stream prints a double
    /// (six significant digits, <c>%g</c>), as the reference's compiled extension prints it.</summary>
    public static string TimelineRender(IReadOnlyList<KeyValue> a)
    {
        ArgumentNullException.ThrowIfNull(a);
        var text = new System.Text.StringBuilder();
        for (int i = 0; i < a.Count; i++)
        {
            if (i > 0)
            {
                text.Append(", ");
            }

            text.Append(Number(a[i].Arg)).Append("->").Append(Number(a[i].Value));
        }

        return text.ToString();
    }

    /// <summary>The wrapper of the aggregate <c>TimelineUnionAgg=</c>: a timeline as its pulse, <c>+1</c> at each
    /// start and <c>-1</c> at each end.</summary>
    public static List<KeyValue> TimelineToPulse(IReadOnlyList<KeyValue> a)
    {
        ArgumentNullException.ThrowIfNull(a);
        var result = new List<KeyValue>(2 * a.Count);
        foreach (KeyValue e in a)
        {
            result.Add(new KeyValue(e.Arg, 1.0));
            result.Add(new KeyValue(e.Value, -1.0));
        }

        return result;
    }

    /// <summary>The semigroup of the aggregate <c>TimelineUnionAgg=</c> (<c>++</c>): the two pulses one after the
    /// other.</summary>
    public static List<KeyValue> PulseConcat(IReadOnlyList<KeyValue> a, IReadOnlyList<KeyValue> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var result = new List<KeyValue>(a.Count + b.Count);
        result.AddRange(a);
        result.AddRange(b);
        return result;
    }

    /// <summary>The unwrapper of the aggregate <c>TimelineUnionAgg=</c>: the changes at the same position added,
    /// then where the running sum is at least 1.</summary>
    public static List<KeyValue> TimelineUnionFinalize(IReadOnlyList<KeyValue> a) => PulseToTimeline(Threshold(CollapsePulses(a), 1.0));

    /// <summary>A double as C++'s <c>std::ostream</c> prints it by default: <c>%g</c> with six significant digits
    /// (<c>1</c>, <c>2.5</c>, <c>1.23457e+06</c>, <c>1e-05</c>, <c>inf</c>, <c>nan</c>).</summary>
    public static string Number(double value)
    {
        if (double.IsNaN(value))
        {
            return double.IsNegative(value) ? "-nan" : "nan";
        }

        if (double.IsInfinity(value))
        {
            return value < 0 ? "-inf" : "inf";
        }

        return value.ToString("G6", CultureInfo.InvariantCulture).Replace('E', 'e');
    }

    private static List<KeyValue> MergePulses(IReadOnlyList<KeyValue> a, IReadOnlyList<KeyValue> b)
    {
        List<KeyValue> sa = SortedByArg(a);
        List<KeyValue> sb = SortedByArg(b);
        var result = new List<KeyValue>(sa.Count + sb.Count);
        int i = 0;
        int j = 0;
        while (i < sa.Count || j < sb.Count)
        {
            if (i == sa.Count)
            {
                result.Add(sb[j++]);
            }
            else if (j == sb.Count)
            {
                result.Add(sa[i++]);
            }
            else if (sb[j].Arg < sa[i].Arg)
            {
                result.Add(sb[j++]);
            }
            else if (sa[i].Arg < sb[j].Arg)
            {
                result.Add(sa[i++]);
            }
            else
            {
                result.Add(new KeyValue(sa[i].Arg, sa[i].Value + sb[j].Value));
                i++;
                j++;
            }
        }

        return result;
    }

    private static List<KeyValue> PulseToTimeline(List<KeyValue> a)
    {
        var result = new List<KeyValue>(a.Count / 2);
        for (int i = 0; i + 1 < a.Count; i += 2)
        {
            result.Add(new KeyValue(a[i].Arg, a[i + 1].Arg));
        }

        return result;
    }

    private static List<KeyValue> CollapsePulses(IReadOnlyList<KeyValue> a)
    {
        var result = new List<KeyValue>();
        foreach (KeyValue e in SortedByArg(a))
        {
            if (result.Count > 0 && result[^1].Arg == e.Arg)
            {
                result[^1] = result[^1] with { Value = result[^1].Value + e.Value };
            }
            else
            {
                result.Add(e);
            }
        }

        return result;
    }

    // Python's sorted(a, key=lambda x: x.arg), stable.
    private static List<KeyValue> SortedByArg(IReadOnlyList<KeyValue> a)
    {
        ArgumentNullException.ThrowIfNull(a);
        var sorted = new List<KeyValue>(a.Count);
        sorted.AddRange(a.OrderBy(static e => e.Arg));
        return sorted;
    }
}
