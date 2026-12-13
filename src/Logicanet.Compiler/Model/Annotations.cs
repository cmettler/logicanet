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
// Ported to C# for Logicanet from compiler/universe.py (class Annotations); changed from the original.

using System.Collections.Frozen;
using System.Collections.Immutable;
using Logicanet.Compiler.Core;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Model;

/// <summary>One annotation clause, evaluated: <c>@Ground(P, "db.t")</c> has subject <c>P</c> and arguments
/// <c>{"1": "db.t"}</c>.</summary>
/// <param name="Name">The annotation, e.g. <c>@Ground</c>.</param>
/// <param name="Subject">The first positional argument: a predicate name, or the text of a string (<c>@Engine("duckdb")</c>).</param>
/// <param name="Arguments">The other arguments; positional ones under <c>"1"</c>, <c>"2"</c>, ...</param>
/// <param name="Text">The clause's text.</param>
public sealed record Annotation(string Name, string Subject, RecordValue Arguments, SourceSpan Text);

/// <summary>Where a grounded predicate is stored: <c>@Ground(P[, table][, overwrite:][, copy_to_file:])</c>.</summary>
public sealed record GroundSpec(string TableName, bool Overwrite, string? CopyToFile);

/// <summary>A loop the runtime runs over grounded predicates:
/// <c>@Iteration(Name, predicates: [P, ...], repetitions: n[, stop_signal:][, stop_cadence:][, mode:])</c>.</summary>
public sealed record IterationSpec(
    string Name,
    ImmutableArray<string> Predicates,
    long Repetitions,
    string? StopSignal,
    long? StopCadence,
    string? Mode,
    SourceSpan Text);

/// <summary>
/// The program's annotations, evaluated and checked as the reference's <c>Annotations</c> does, with typed accessors.
/// </summary>
public sealed class Annotations
{
    /// <summary>The annotations the reference knows; any other <c>@Name</c> clause is an error.</summary>
    public static ImmutableArray<string> Known { get; } =
    [
        "@Limit", "@OrderBy", "@Ground", "@Flag", "@DefineFlag", "@NoInject", "@Make", "@CompileAsTvf", "@With",
        "@NoWith", "@CompileAsUdf", "@ResetFlagValue", "@Dataset", "@AttachDatabase", "@Engine", "@Recursive",
        "@Iteration", "@BareAggregation", "@DifferentiallyPrivate", "@Extension", "@NeuralTarget",
    ];

    /// <summary>The engines the reference has dialects for (<c>dialects.DIALECTS</c>).</summary>
    public static FrozenSet<string> Engines { get; } =
        new[] { "bigquery", "sqlite", "psql", "presto", "trino", "databricks", "duckdb", "clickhouse" }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> KnownSet = Known.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> MustAnnotateExistingPredicates =
        new[] { "@Limit", "@OrderBy", "@NoInject", "@CompileAsTvf", "@With", "@NoWith", "@CompileAsUdf" }.ToFrozenSet(StringComparer.Ordinal);

    private readonly Dictionary<string, OrderedDictionary<string, Annotation>> bySubject;
    private readonly string defaultEngine;

    private Annotations(
        Dictionary<string, OrderedDictionary<string, Annotation>> bySubject,
        ImmutableDictionary<string, AnnotationValue> flagValues,
        string defaultEngine)
    {
        this.bySubject = bySubject;
        FlagValues = flagValues;
        this.defaultEngine = defaultEngine;
    }

    /// <summary>Flag values: <c>@DefineFlag</c> defaults, overridden by <c>@ResetFlagValue</c>, then by the user's flags.</summary>
    public ImmutableDictionary<string, AnnotationValue> FlagValues { get; }

    /// <summary>
    /// Evaluates and checks the annotation clauses. First <c>@DefineFlag</c> and <c>@ResetFlagValue</c> alone, to
    /// know the flags; then every annotation, where <c>FlagValue("name")</c> reads them.
    /// </summary>
    /// <param name="clauses">The program's clauses; the annotations among them are evaluated, the others name the
    /// predicates that exist.</param>
    /// <param name="userFlags">Flags given by the user; each must be declared by <c>@DefineFlag</c>, except
    /// <c>logica_default_engine</c>.</param>
    public static Annotations Collect(IReadOnlyList<Clause> clauses, IReadOnlyDictionary<string, string>? userFlags = null)
    {
        ArgumentNullException.ThrowIfNull(clauses);
        userFlags ??= ImmutableDictionary<string, string>.Empty;
        string defaultEngine = userFlags.TryGetValue("logica_default_engine", out string? engine) ? engine : "duckdb";

        Dictionary<string, OrderedDictionary<string, Annotation>> flags = Extract(clauses, ["@DefineFlag", "@ResetFlagValue"], null);
        ImmutableDictionary<string, AnnotationValue> flagValues = BuildFlagValues(flags, userFlags);
        Dictionary<string, OrderedDictionary<string, Annotation>> all = Extract(clauses, null, flagValues);
        var annotations = new Annotations(all, flagValues, defaultEngine);
        annotations.CheckAnnotatedObjects(clauses);
        return annotations;
    }

    /// <summary>The annotations of one kind, by subject, in program order.</summary>
    public IReadOnlyCollection<Annotation> All(string name) =>
        bySubject.TryGetValue(name, out var annotations) ? annotations.Values : [];

    /// <summary>The annotation <paramref name="name"/> of <paramref name="subject"/>, or null.</summary>
    public Annotation? Get(string name, string subject) =>
        bySubject.TryGetValue(name, out var annotations) && annotations.TryGetValue(subject, out Annotation? annotation) ? annotation : null;

    /// <summary>The engine: the subject of the one <c>@Engine</c>, or the default.</summary>
    public string Engine
    {
        get
        {
            string engine = Singleton("@Engine", defaultEngine);
            return Engines.Contains(engine)
                ? engine
                : throw new LogicaCompileException($"Unrecognized engine: {engine}", Get("@Engine", engine)?.Text ?? default);
        }
    }

    /// <summary>The schema of grounded tables: the subject of the one <c>@Dataset</c>, or the engine's default.</summary>
    public string Dataset => Singleton("@Dataset", Engine switch
    {
        "psql" or "duckdb" => "logica_home",
        "clickhouse" => "default",
        "sqlite" when Get("@AttachDatabase", "logica_home") is not null => "logica_home",
        _ => "logica_test",
    });

    /// <summary><c>limit(n)</c> or <c>@Limit(P, n)</c>.</summary>
    public long? Limit(string predicate)
    {
        if (Get("@Limit", predicate) is not { } annotation)
        {
            return null;
        }

        return annotation.Arguments.Positional() is [IntegerValue { Value: var limit }] && limit >= long.MinValue && limit <= long.MaxValue
            ? (long)limit
            : throw new LogicaCompileException($"Bad limit specification for predicate {predicate}.", annotation.Text);
    }

    /// <summary><c>order_by(...)</c> or <c>@OrderBy(P, ...)</c>: the column names, a <c>"DESC"</c> after a column.</summary>
    public ImmutableArray<AnnotationValue>? OrderBy(string predicate) => Get("@OrderBy", predicate)?.Arguments.Positional();

    /// <summary><c>@NoInject(P)</c>.</summary>
    public bool NoInject(string predicate) => Get("@NoInject", predicate) is not null;

    /// <summary><c>@With(P)</c>.</summary>
    public bool ForceWith(string predicate) => Get("@With", predicate) is not null;

    /// <summary><c>@NoWith(P)</c>.</summary>
    public bool ForceNoWith(string predicate) => Get("@NoWith", predicate) is not null;

    /// <summary>Whether <paramref name="predicate"/>, when not inlined, becomes a CTE.</summary>
    public bool With(string predicate)
    {
        bool with = ForceWith(predicate);
        bool noWith = ForceNoWith(predicate);
        if (with && noWith)
        {
            throw new LogicaCompileException(
                "Predicate is annotated both with @With and @NoWith.", Get("@With", predicate)!.Text);
        }

        return with || (!noWith && Ground(predicate) is null);
    }

    /// <summary>Whether <paramref name="predicate"/> may be inlined into the rules that use it: no ordering, limit,
    /// grounding, <c>@NoInject</c> or <c>@With</c>.</summary>
    public bool OkInjection(string predicate) =>
        OrderBy(predicate) is null && Limit(predicate) is null && Ground(predicate) is null && !NoInject(predicate)
        && !ForceWith(predicate);

    /// <summary>Where a grounded predicate is stored, or null if it is not grounded.</summary>
    public GroundSpec? Ground(string predicate)
    {
        if (Get("@Ground", predicate) is not { } annotation)
        {
            return null;
        }

        string table;
        switch (annotation.Arguments["1"])
        {
            case null:
                table = Dataset + "." + predicate;
                break;
            case StringValue { Value: var name }:
                table = name;
                break;
            case PredicateValue { Predicate: var other }:
                table = Ground(other)?.TableName
                    ?? throw new LogicaCompileException("Predicate grounded to a non-grounded predicate.", annotation.Text);
                break;
            default:
                throw new LogicaCompileException("Ground table must be a string or a grounded predicate.", annotation.Text);
        }

        bool overwrite = annotation.Arguments["overwrite"] is not BoolValue { Value: false };
        string? copyToFile = annotation.Arguments["copy_to_file"] is StringValue { Value: var path } ? path : null;
        if (copyToFile is not null && Engine != "duckdb")
        {
            throw new LogicaCompileException("Copying to file is only supported on DuckDB engine.", annotation.Text);
        }

        return new GroundSpec(table, overwrite, copyToFile);
    }

    /// <summary>The predicates compiled as user-defined functions (<c>@CompileAsUdf</c>, <c>F(x) --&gt; e</c>).</summary>
    public IEnumerable<string> CompileAsUdf => All("@CompileAsUdf").Select(static a => a.Subject);

    /// <summary>The <c>@Recursive</c> annotations, typed, in program order.</summary>
    public ImmutableArray<RecursionSpec> Recursive => RecursionAnalysis.Specs(this);

    /// <summary>The <c>@Iteration</c> loops, in program order.</summary>
    public ImmutableArray<IterationSpec> Iterations =>
        [.. All("@Iteration").Select(static a => new IterationSpec(
            a.Subject,
            a.Arguments["predicates"] switch
            {
                null => throw new LogicaCompileException("Iteration must specify list of predicates.", a.Text),
                ListValue list when list.Elements.All(static e => e is PredicateValue) =>
                    [.. list.Elements.Select(static e => ((PredicateValue)e).Predicate)],
                _ => throw new LogicaCompileException("The predicates of an iteration must be a list of predicates.", a.Text),
            },
            a.Arguments["repetitions"] switch
            {
                null => throw new LogicaCompileException("Iteration must specify number of repetitions.", a.Text),
                IntegerValue { Value: var n } when n >= long.MinValue && n <= long.MaxValue => (long)n,
                _ => throw new LogicaCompileException("The repetitions of an iteration must be an integer.", a.Text),
            },
            a.Arguments["stop_signal"] is StringValue { Value: var signal } ? signal : null,
            a.Arguments["stop_cadence"] is IntegerValue { Value: var cadence } && cadence >= long.MinValue && cadence <= long.MaxValue
                ? (long)cadence
                : null,
            a.Arguments["mode"] is StringValue { Value: var mode } ? mode : null,
            a.Text))];

    /// <summary>The databases to attach, <c>@AttachDatabase("alias", "path")</c>: alias and path, in program order.
    /// On SQLite a program with grounded predicates also attaches <c>logica_test</c> in memory.</summary>
    public ImmutableArray<KeyValuePair<string, string>> AttachedDatabases
    {
        get
        {
            var result = ImmutableArray.CreateBuilder<KeyValuePair<string, string>>();
            foreach (Annotation annotation in All("@AttachDatabase"))
            {
                string path = annotation.Arguments["1"] is StringValue { Value: var p }
                    ? p
                    : throw new LogicaCompileException("@AttachDatabase must have a single argument.", annotation.Text);
                result.Add(new KeyValuePair<string, string>(annotation.Subject, path));
            }

            if (Engine == "sqlite" && !result.Any(static a => a.Key == "logica_test") && All("@Ground").Count > 0)
            {
                result.Add(new KeyValuePair<string, string>("logica_test", ":memory:"));
            }

            return result.ToImmutable();
        }
    }

    /// <summary>The DuckDB extensions to load, <c>@Extension("name")</c>, in program order.</summary>
    public IEnumerable<string> Extensions => All("@Extension").Select(static a => a.Subject);

    private string Singleton(string name, string defaultValue)
    {
        IReadOnlyCollection<Annotation> annotations = All(name);
        if (annotations.Count == 0)
        {
            return defaultValue;
        }

        if (annotations.Count > 1)
        {
            throw new LogicaCompileException(
                $"Single {name} must be provided. Provided: [{string.Join(", ", annotations.Select(static a => $"'{a.Subject}'"))}]",
                annotations.First().Text);
        }

        return annotations.First().Subject;
    }

    private static ImmutableDictionary<string, AnnotationValue> BuildFlagValues(
        Dictionary<string, OrderedDictionary<string, Annotation>> flags, IReadOnlyDictionary<string, string> userFlags)
    {
        var values = ImmutableDictionary.CreateBuilder<string, AnnotationValue>(StringComparer.Ordinal);
        foreach (string name in (ReadOnlySpan<string>)["@DefineFlag", "@ResetFlagValue"])
        {
            if (flags.TryGetValue(name, out var annotations))
            {
                foreach (Annotation flag in annotations.Values)
                {
                    values[flag.Subject] = flag.Arguments["1"] ?? new StringValue("${" + flag.Subject + "}");
                }
            }
        }

        var defined = new HashSet<string>(flags.TryGetValue("@DefineFlag", out var defines) ? defines.Keys : [], StringComparer.Ordinal)
        {
            "logica_default_engine",
        };
        var undefined = userFlags.Keys.Where(f => !defined.Contains(f)).ToList();
        if (undefined.Count > 0)
        {
            string list = "[" + string.Join(", ", undefined.Select(static f => $"'{f}'")) + "]";
            throw new LogicaCompileException($"Undefined flags used: {list}", new SourceSpan(list));
        }

        foreach (var (flag, value) in userFlags)
        {
            values[flag] = new StringValue(value);
        }

        return values.ToImmutable();
    }

    // The reference's ExtractAnnotations: annotation name -> subject -> evaluated arguments, in program order.
    private static Dictionary<string, OrderedDictionary<string, Annotation>> Extract(
        IReadOnlyList<Clause> clauses, string[]? restrictTo, IReadOnlyDictionary<string, AnnotationValue>? flagValues)
    {
        var result = new Dictionary<string, OrderedDictionary<string, Annotation>>(StringComparer.Ordinal);
        foreach (Clause clause in clauses)
        {
            string name = clause.Predicate;
            if (restrictTo is not null && Array.IndexOf(restrictTo, name) < 0)
            {
                continue;
            }

            if (!clause.IsAnnotation)
            {
                continue;
            }

            if (!KnownSet.Contains(name))
            {
                throw new LogicaCompileException(
                    $"Only {string.Join(", ", Known[..^1])} and {Known[^1]} special predicates are allowed.", clause.FullText);
            }

            RecordValue fields = new AnnotationEvaluator(name, clause.FullText, flagValues).EvaluateHead(clause.Head);
            string subject = fields["0"] switch
            {
                PredicateValue { Predicate: var predicate } => predicate,
                StringValue { Value: var text } => text,
                null => throw new LogicaCompileException("An annotation needs a subject: its first argument.", clause.FullText),
                var other => SubjectKey(other),
            };
            var arguments = new RecordValue([.. fields.Fields.Where(static f => f.Key != "0")]);
            if (name is "@OrderBy" or "@Limit" or "@NoInject")
            {
                if (arguments.Positional() is not { } positional)
                {
                    throw new LogicaCompileException("@OrderBy and @Limit may only have positional arguments.", clause.FullText);
                }

                if (name == "@Limit" && positional.Length != 1)
                {
                    throw new LogicaCompileException(
                        "Annotation @Limit must have exactly two arguments: predicate and limit.", clause.FullText);
                }
            }

            if (!result.TryGetValue(name, out var annotations))
            {
                annotations = new OrderedDictionary<string, Annotation>(StringComparer.Ordinal);
                result[name] = annotations;
            }

            if (annotations.TryGetValue(subject, out Annotation? before))
            {
                throw new LogicaCompileException(
                    $"{name} annotates {subject} more than once: {before.Text}, {clause.FullText}", clause.FullText);
            }

            annotations[subject] = new Annotation(name, subject, arguments, clause.FullText);
        }

        return result;
    }

    // A subject that is neither a predicate nor a string: the reference keys its dictionary by the Python value.
    private static string SubjectKey(AnnotationValue value) =>
        value switch
        {
            IntegerValue i => i.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            FloatValue f => f.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            BoolValue b => b.Value ? "True" : "False",
            NullValue => "None",
            _ => throw new LogicaCompileException("An annotation's subject must be a predicate or a constant.", default),
        };

    // Annotations that name a predicate must name one that exists (a rule head, grounded, or made by a functor).
    private void CheckAnnotatedObjects(IReadOnlyList<Clause> clauses)
    {
        var predicates = new HashSet<string>(clauses.Select(static c => c.Predicate), StringComparer.Ordinal);
        predicates.UnionWith(All("@Ground").Select(static a => a.Subject));
        predicates.UnionWith(All("@Make").Select(static a => a.Subject));
        foreach (string name in Known)
        {
            if (!MustAnnotateExistingPredicates.Contains(name))
            {
                continue;
            }

            foreach (Annotation annotation in All(name))
            {
                if (!predicates.Contains(annotation.Subject))
                {
                    throw new LogicaCompileException(
                        $"Annotation {name} must be applied to an existing predicate, but it was applied to a non-existing "
                        + $"predicate {annotation.Subject}.",
                        annotation.Text);
                }
            }
        }
    }
}
