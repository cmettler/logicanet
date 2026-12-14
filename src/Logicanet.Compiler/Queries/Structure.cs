// Copyright 2020 Google LLC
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
// Ported to C# for Logicanet from compiler/rule_translate.py (RuleStructure, ElliminateInternalVariables,
// UnificationsToConstraints, ExtractPredicateStructure, ExtractInclusionStructure, ExtractConjunctiveStructure) and
// compiler/universe.py (InjectStructure); changed from the original.

using System.Collections.Immutable;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Queries;

/// <summary>A table of a structure: the predicate as written, and what it reads once resolved.</summary>
internal sealed class DTable(string predicate, RelationRef relation)
{
    public string Predicate { get; } = predicate;

    public RelationRef Relation { get; } = relation;

    /// <summary>The phase context the table's predicate is read in, for injection.</summary>
    public QueryContext? Context { get; init; }

    /// <summary>The instance of the clause the atom is written in: what the second type pass reads its signature
    /// from.</summary>
    public QueryContext? ReadIn { get; set; }

    /// <summary>For a DuckDB table function (U2): the function, whose parameters say which named arguments are its
    /// inputs.</summary>
    public Model.DuckDbFunction? Function { get; init; }

    /// <summary>For a DuckDB table function: the arguments of the call (positional ones, and named ones that are
    /// parameters of the function); substitution changes them in place.</summary>
    public List<KeyValuePair<FieldKey, DTerm>> Inputs { get; } = [];
}

/// <summary>An entry of <c>vars_map</c>: a column of a table (or an unnesting's variable, table null).</summary>
internal sealed record DColumn(DTable? Table, FieldKey Field, DVar Variable)
{
    /// <summary>For <c>..r</c> after other fields: those fields, which the row leaves out (defect C3, fixed).</summary>
    public ImmutableArray<string> Except { get; init; } = [];
}

/// <summary>A pending equality <c>{left, right}</c>; substitution changes its sides in place.</summary>
internal sealed class DUnification(DTerm left, DTerm right)
{
    public DTerm Left { get; set; } = left;

    public DTerm Right { get; set; } = right;
}

/// <summary>An entry of the synonym log, for the messages of elimination.</summary>
internal sealed record LoggedVariable(string Name, string Predicate, bool IsUser);

/// <summary>
/// The reference's <c>RuleStructure</c> while it is built: tables, column variables, pending unifications,
/// constraints, select, unnestings. Mutable; it never leaves rung 5.
/// </summary>
internal sealed class Structure
{
    public required string Predicate { get; init; }

    public required SourceSpan FullText { get; init; }

    public bool Distinct { get; set; }

    public List<DTable> Tables { get; set; } = [];

    /// <summary><c>vars_map</c> in insertion order.</summary>
    public List<DColumn> Columns { get; set; } = [];

    public List<DUnification> Unifications { get; } = [];

    public List<DTerm> Constraints { get; } = [];

    public List<KeyValuePair<FieldKey, DTerm>> Select { get; } = [];

    public HashSet<FieldKey> Aggregated { get; } = [];

    public List<KeyValuePair<DVar, DTerm>> Unnestings { get; } = [];

    /// <summary>The structure of the rule a combine is printed from: its vocabulary is this one's external
    /// one.</summary>
    public Structure? Outer { get; init; }

    public Dictionary<DVar, List<LoggedVariable>> SynonymLog { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The arguments of a function compiled by itself (<c>FunctionSql</c>'s external vocabulary
    /// <c>{v: v}</c>): bound from outside, so never eliminated.</summary>
    public HashSet<DVar>? Parameters { get; set; }

    /// <summary>The column or unnesting of a variable (<c>inv_vars_map</c>).</summary>
    public DColumn? ColumnOf(DVar variable)
    {
        foreach (DColumn column in Columns)
        {
            if (ReferenceEquals(column.Variable, variable))
            {
                return column;
            }
        }

        return null;
    }

    /// <summary><c>ExtractedVariables</c>: own columns and unnestings, and everything outer.</summary>
    public bool IsExtracted(DVar variable)
    {
        for (Structure? s = this; s is not null; s = s.Outer)
        {
            if (s.ColumnOf(variable) is not null || s.Parameters?.Contains(variable) == true)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary><c>InternalVariables</c>: mentioned outside combines, not extracted.</summary>
    public HashSet<DVar> InternalVariables()
    {
        var all = new HashSet<DVar>(ReferenceEqualityComparer.Instance);
        foreach (var (_, term) in Select)
        {
            Terms.Mentioned(term, all, false);
        }

        foreach (DUnification u in Unifications)
        {
            Terms.Mentioned(u.Left, all, false);
            Terms.Mentioned(u.Right, all, false);
        }

        foreach (DTerm c in Constraints)
        {
            Terms.Mentioned(c, all, false);
        }

        foreach (var (variable, list) in Unnestings)
        {
            all.Add(variable);
            Terms.Mentioned(list, all, false);
        }

        foreach (DTable table in Tables)
        {
            foreach (var (_, input) in table.Inputs)
            {
                Terms.Mentioned(input, all, false);
            }
        }

        all.RemoveWhere(IsExtracted);
        return all;
    }

    /// <summary><c>ReplaceVariableEverywhere</c>: the synonym log, then every mention, into combines too.</summary>
    public void ReplaceEverywhere(DVar variable, DTerm value)
    {
        if (value is DVarRef target)
        {
            if (!SynonymLog.TryGetValue(target.Variable, out List<LoggedVariable>? log))
            {
                log = [];
            }

            log.Add(new LoggedVariable(variable.Name, Predicate, variable.IsUser));
            if (SynonymLog.TryGetValue(variable, out List<LoggedVariable>? earlier))
            {
                log.AddRange(earlier);
            }

            SynonymLog[target.Variable] = log;
        }

        for (int i = 0; i < Unnestings.Count; i++)
        {
            Unnestings[i] = new KeyValuePair<DVar, DTerm>(Unnestings[i].Key, Terms.Replace(Unnestings[i].Value, variable, value));
        }

        foreach (DTable table in Tables)
        {
            for (int i = 0; i < table.Inputs.Count; i++)
            {
                table.Inputs[i] = new KeyValuePair<FieldKey, DTerm>(table.Inputs[i].Key, Terms.Replace(table.Inputs[i].Value, variable, value));
            }
        }

        for (int i = 0; i < Select.Count; i++)
        {
            Select[i] = new KeyValuePair<FieldKey, DTerm>(Select[i].Key, Terms.Replace(Select[i].Value, variable, value));
        }

        foreach (DUnification u in Unifications)
        {
            u.Left = Terms.Replace(u.Left, variable, value);
            u.Right = Terms.Replace(u.Right, variable, value);
        }

        for (int i = 0; i < Constraints.Count; i++)
        {
            Constraints[i] = Terms.Replace(Constraints[i], variable, value);
        }
    }

    private bool AllExtracted(HashSet<DVar> variables)
    {
        foreach (DVar v in variables)
        {
            if (!IsExtracted(v))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// <c>ElliminateInternalVariables</c>: substitutes variables by what they are unified with, pass after pass, until
    /// a pass assigns nothing. A user variable takes the other side of its first unification that does not contain it;
    /// a made variable only an expression of columns, unnestings and outer variables. Records are destructured when
    /// <paramref name="unfoldRecords"/>.
    /// </summary>
    /// <remarks>The reference does not count a destructuring as progress (<c>global done</c>, defect C1 of report 09),
    /// so a rule compiles or not depending on the order of its body; here it counts.</remarks>
    public void Eliminate(bool assertFull, bool unfoldRecords)
    {
        HashSet<DVar> variables = InternalVariables();
        while (true)
        {
            bool done = true;
            Unifications.RemoveAll(static u => Terms.Same(u.Left, u.Right));
            foreach (DUnification u in Unifications)
            {
                for (int side = 0; side < 2; side++)
                {
                    DTerm k = side == 0 ? u.Left : u.Right;
                    DTerm r = side == 0 ? u.Right : u.Left;
                    if (Terms.Same(k, r))
                    {
                        continue;
                    }

                    if (k is DVarRef kv && variables.Contains(kv.Variable)
                        && !Terms.Mentioned(r, true).Contains(kv.Variable)
                        && (AllExtracted(Terms.Mentioned(r, false)) || kv.Variable.IsUser))
                    {
                        ReplaceEverywhere(kv.Variable, r);
                        done = false;
                    }
                }

                if (unfoldRecords)
                {
                    for (int side = 0; side < 2; side++)
                    {
                        DTerm k = side == 0 ? u.Left : u.Right;
                        DTerm r = side == 0 ? u.Right : u.Left;
                        if (Terms.Same(k, r))
                        {
                            continue;
                        }

                        if (k is DNode { Kind: DKind.Record } record && AllExtracted(Terms.Mentioned(r, false)))
                        {
                            done &= AssignToRecord(record, r, Terms.Mentioned(r, true), variables).Count == 0;
                        }
                    }
                }
            }

            if (!done)
            {
                continue;
            }

            variables = InternalVariables();
            if (variables.Count == 0)
            {
                return;
            }

            if (assertFull)
            {
                var violators = new SortedSet<string>(StringComparer.Ordinal);
                foreach (DVar v in variables)
                {
                    foreach (LoggedVariable logged in SynonymLog.GetValueOrDefault(v) ?? [])
                    {
                        if (logged.Predicate == Predicate && logged.IsUser)
                        {
                            violators.Add(logged.Name);
                        }
                    }

                    if (v.IsUser)
                    {
                        violators.Add(v.Name);
                    }
                }

                if (violators.Count > 0)
                {
                    throw new LogicaCompileException($"Found no way to assign variables: {string.Join(", ", violators)}.", FullText);
                }

                // The reference lists these in a set's order (defect C5 of report 09); here they are sorted.
                var unassigned = variables.SelectMany(v => SynonymLog.GetValueOrDefault(v) ?? []).Where(static l => l.IsUser)
                    .OrderBy(static l => l.Name, StringComparer.Ordinal).ThenBy(static l => l.Predicate, StringComparer.Ordinal).ToList();
                if (unassigned.Count == 0)
                {
                    throw new LogicaCompileException(
                        "Logica needs better error messages: purely internal variable was not eliminated. It looks like you have "
                        + "not passed a required argument to some called predicate.",
                        FullText);
                }

                throw new LogicaCompileException(
                    $"While compiling predicate {Predicate} there was found no way to assign variables: "
                    + string.Join(", ", unassigned.Select(static l => $"{l.Name} in rule for {l.Predicate}")) + ".",
                    FullText);
            }

            var names = new SortedSet<string>(variables.Where(static v => v.IsUser).Select(static v => v.Name), StringComparer.Ordinal);
            if (names.Count > 0)
            {
                throw new LogicaCompileException(
                    $"Found no way to assign variables: {string.Join(", ", names)}. This error might also come from injected sub-rules.",
                    FullText);
            }

            return;
        }
    }

    // AssignToRecord: each field of the target that is an internal variable not in the source becomes source.field; a
    // field that is a record recurses. The reference changes the record in place while it goes through its fields, so
    // a later field sees what an earlier one assigned. Returns the assignments made.
    private List<KeyValuePair<DVar, DTerm>> AssignToRecord(DNode target, DTerm source, HashSet<DVar> sourceVariables, HashSet<DVar> variables)
    {
        var assigned = new List<KeyValuePair<DVar, DTerm>>();
        for (int i = 0; i < target.Arguments.Length; i++)
        {
            FieldKey field = target.Arguments[i].Key;
            DNode Subscript() => new DNode { Kind = DKind.Subscript, Field = field, Child = source };
            List<KeyValuePair<DVar, DTerm>> made = [];
            if (target.Arguments[i].Value is DVarRef v && variables.Contains(v.Variable) && !sourceVariables.Contains(v.Variable))
            {
                DNode subscript = Subscript();
                ReplaceEverywhere(v.Variable, subscript);
                made.Add(new KeyValuePair<DVar, DTerm>(v.Variable, subscript));
            }
            else if (target.Arguments[i].Value is DNode { Kind: DKind.Record } inner)
            {
                made = AssignToRecord(inner, Subscript(), sourceVariables, variables);
            }

            foreach (var (variable, value) in made)
            {
                target = (DNode)Terms.Replace(target, variable, value);
            }

            assigned.AddRange(made);
        }

        return assigned;
    }

    /// <summary><c>UnificationsToConstraints</c>: what is left becomes <c>left == right</c>.</summary>
    public void UnificationsToConstraints()
    {
        foreach (DUnification u in Unifications)
        {
            if (!Terms.Same(u.Left, u.Right))
            {
                Constraints.Add(DNode.Call("==", DNode.Arg(FieldKey.Left, u.Left), DNode.Arg(FieldKey.Right, u.Right)));
            }
        }
    }
}
