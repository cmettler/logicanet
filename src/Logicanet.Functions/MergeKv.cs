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
// Ported to C# for Logicanet from examples/extensions/mergekv.py; changed from the original.

namespace Logicanet.Functions;

/// <summary>An entry of a key-value list: Logica's <c>arg -&gt; value</c> with a string key, DuckDB's
/// <c>STRUCT(arg VARCHAR, value DOUBLE)</c>.</summary>
public readonly record struct NamedValue(string Arg, double Value);

/// <summary>The reference's mergekv extension (<c>examples/extensions/mergekv.py</c>): the aggregate <c>MergeKV=</c>
/// adds key-value lists key by key.</summary>
public static class MergeKv
{
    /// <summary>
    /// The semigroup of <c>MergeKV=</c>: the two lists merged by key (code point order), the values of the same key
    /// added. The reference reads past the end of the second list when the first has keys left (its first test
    /// indexes the second list before checking that list's end); here each list's end is checked first.
    /// </summary>
    public static List<NamedValue> MergeKV(IReadOnlyList<NamedValue> a, IReadOnlyList<NamedValue> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        List<NamedValue> sa = [.. a.OrderBy(static e => e.Arg, CodePoints.Order)];
        List<NamedValue> sb = [.. b.OrderBy(static e => e.Arg, CodePoints.Order)];
        var result = new List<NamedValue>(sa.Count + sb.Count);
        int i = 0;
        int j = 0;
        while (i < sa.Count || j < sb.Count)
        {
            if (i == sa.Count || (j < sb.Count && CodePoints.Order.Compare(sb[j].Arg, sa[i].Arg) < 0))
            {
                result.Add(sb[j++]);
            }
            else if (j == sb.Count || CodePoints.Order.Compare(sa[i].Arg, sb[j].Arg) < 0)
            {
                result.Add(sa[i++]);
            }
            else
            {
                result.Add(new NamedValue(sa[i].Arg, sa[i].Value + sb[j].Value));
                i++;
                j++;
            }
        }

        return result;
    }
}
