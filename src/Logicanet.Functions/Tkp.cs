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
// Ported to C# for Logicanet from examples/extensions/tkp.py; changed from the original.

namespace Logicanet.Functions;

/// <summary>A probabilistic fact: <c>{predicate, args, probability}</c>, <c>args</c> the JSON text of its arguments.</summary>
public sealed record Fact(string Predicate, string Args, double Probability);

/// <summary>A proof: the facts it needs, all of them.</summary>
public sealed record Proof(IReadOnlyList<Fact> Facts);

/// <summary>
/// The reference's top-k-proofs extension (<c>examples/extensions/tkp.py</c>): the value of a predicate is a
/// disjunction of proofs, each a conjunction of probabilistic facts, kept to the k likeliest proofs. DuckDB's type is
/// <c>STRUCT(facts STRUCT(predicate VARCHAR, args VARCHAR, probability DOUBLE)[])[]</c>.
/// </summary>
public static class Tkp
{
    /// <summary><c>TkpProbConjunction(a, b)</c>: every proof of <paramref name="a"/> with every proof of
    /// <paramref name="b"/>, their facts merged, canonical and not truncated.</summary>
    public static List<Proof> TkpProbConjunction(IReadOnlyList<Proof> a, IReadOnlyList<Proof> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var proofs = new List<Proof>(a.Count * b.Count);
        foreach (Proof x in a)
        {
            foreach (Proof y in b)
            {
                var facts = new List<Fact>(x.Facts.Count + y.Facts.Count);
                facts.AddRange(x.Facts);
                facts.AddRange(y.Facts);
                proofs.Add(new Proof(DedupFacts(facts)));
            }
        }

        return Canonicalize(proofs, -1);
    }

    /// <summary><c>TkpTop(proofs, k)</c>: the proofs canonical (duplicates and absorbed proofs dropped, likeliest
    /// first, ties by their text) and cut to <paramref name="k"/>; a negative <paramref name="k"/> keeps all.</summary>
    public static List<Proof> TkpTop(IReadOnlyList<Proof> proofs, long k) => Canonicalize(proofs, k);

    /// <summary>
    /// <c>TkpProbability(v)</c>: the probability that at least one of the proofs holds, the facts independent: exact
    /// inclusion and exclusion over the proofs as stored (exponential in their number; proofs a cut dropped count for
    /// nothing).
    /// </summary>
    public static double TkpProbability(IReadOnlyList<Proof> v)
    {
        ArgumentNullException.ThrowIfNull(v);
        int n = v.Count;
        if (n > 62)
        {
            throw new ArgumentException($"TkpProbability of {n} proofs: inclusion and exclusion over 2^{n} subsets is out of reach.", nameof(v));
        }

        long count = 1L << n;
        double total = 0.0;
        for (long subset = 1; subset < count; subset++)
        {
            var merged = new List<Fact>();
            int size = 0;
            for (int p = 0; p < n; p++)
            {
                if (((subset >> p) & 1) == 1)
                {
                    merged.AddRange(v[p].Facts);
                    size++;
                }
            }

            double sign = size % 2 == 1 ? 1.0 : -1.0;
            total += sign * Probability(DedupFacts(merged));
        }

        return total;
    }

    /// <summary>A fact's text: <c>predicate(args)</c>.</summary>
    public static string FactIdentity(Fact fact)
    {
        ArgumentNullException.ThrowIfNull(fact);
        return fact.Predicate + "(" + fact.Args + ")";
    }

    private static string ProofIdentity(Proof proof) => string.Concat(proof.Facts.Select(static f => FactIdentity(f) + ";"));

    private static double Probability(IReadOnlyList<Fact> facts)
    {
        double result = 1.0;
        foreach (Fact f in facts)
        {
            result *= f.Probability;
        }

        return result;
    }

    // The facts sorted by their text, each once.
    private static List<Fact> DedupFacts(List<Fact> facts)
    {
        var ordered = facts.Select(static f => (Fact: f, Id: FactIdentity(f))).OrderBy(static f => f.Id, CodePoints.Order).ToList();
        var result = new List<Fact>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            if (i == 0 || ordered[i].Id != ordered[i - 1].Id)
            {
                result.Add(ordered[i].Fact);
            }
        }

        return result;
    }

    // Whether every fact of a is in b; both are sorted by their facts' text.
    private static bool IsSubsetOf(Proof a, Proof b)
    {
        int i = 0;
        int j = 0;
        while (i < a.Facts.Count)
        {
            if (j == b.Facts.Count)
            {
                return false;
            }

            string ai = FactIdentity(a.Facts[i]);
            string bj = FactIdentity(b.Facts[j]);
            if (ai == bj)
            {
                i++;
                j++;
            }
            else if (CodePoints.Order.Compare(bj, ai) < 0)
            {
                j++;
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    // Dedup, absorption, order (probability descending, then text), top k; k < 0 keeps all. Two stable sorts, as the
    // reference: by text, then by probability descending.
    private static List<Proof> Canonicalize(IReadOnlyList<Proof> proofs, long k)
    {
        ArgumentNullException.ThrowIfNull(proofs);
        List<Proof> ordered = [.. proofs
            .OrderBy(ProofIdentity, CodePoints.Order)
            .OrderBy(static p => -Probability(p.Facts))];
        var result = new List<Proof>();
        foreach (Proof proof in ordered)
        {
            // A duplicate, or absorbed by a likelier proof.
            bool keep = !result.Any(kept => IsSubsetOf(kept, proof));
            if (keep)
            {
                result.Add(proof);
                if (k >= 0 && result.Count == k)
                {
                    return result;
                }
            }
        }

        return result;
    }
}
