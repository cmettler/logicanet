using Apache.Arrow;
using Apache.Arrow.Types;
using Fabricator.Bridge;
using Logicanet.Functions;

namespace Logicanet.Fabricator;

/// <summary>
/// The functions of the reference's example extensions (F9, decision of 2026-12-14), as DuckDB functions of this
/// plugin, under the reference's names: the timeline extension's <c>PulseMult</c>, <c>PulseSum</c>, <c>Threshold</c>,
/// <c>TimelineUnion</c>, <c>TimelineIntersect</c>, <c>TimelineRender</c> and aggregates <c>PulseAdd</c>,
/// <c>TimelineUnionAgg</c>, <c>TimelineIntersectAgg</c>; the tkp extension's <c>TkpProbConjunction</c>,
/// <c>TkpTop</c>, <c>TkpProbability</c>; the mergekv extension's aggregate <c>MergeKV</c>. A program that says
/// <c>@Extension("timeline")</c> (or <c>"tkp"</c>, <c>"mergekv"</c>) finds them without a <c>LOAD</c>.
/// As the reference's compiled functions: a NULL argument gives NULL, an aggregate skips NULL rows and is NULL for a
/// group without a value.
/// </summary>
internal static class HostFunctions
{
    /// <summary>The extensions whose functions these are: a program's <c>@Extension</c> of one loads nothing.</summary>
    public static IReadOnlySet<string> Extensions { get; } = new HashSet<string>(["timeline", "tkp", "mergekv"], StringComparer.Ordinal);

    public static IEnumerable<IScalarFunction> Scalars =>
    [
        new HostScalar("PulseMult", [("a", Arrows.Pulse), ("s", DoubleType.Default)], Arrows.Pulse,
            (b, i) => Timeline.PulseMult(Arrows.ReadPulse(b.Column(0), i), Arrows.Double(b.Column(1), i)), Arrows.Pulses),
        new HostScalar("PulseSum", [("a", Arrows.Pulse)], Arrows.Pulse, (b, i) => Timeline.PulseSum(Arrows.ReadPulse(b.Column(0), i)), Arrows.Pulses),
        new HostScalar("Threshold", [("a", Arrows.Pulse), ("threshold", DoubleType.Default)], Arrows.Pulse,
            (b, i) => Timeline.Threshold(Arrows.ReadPulse(b.Column(0), i), Arrows.Double(b.Column(1), i)), Arrows.Pulses),
        new HostScalar("TimelineUnion", [("a", Arrows.Pulse), ("b", Arrows.Pulse)], Arrows.Pulse,
            (b, i) => Timeline.TimelineUnion(Arrows.ReadPulse(b.Column(0), i), Arrows.ReadPulse(b.Column(1), i)), Arrows.Pulses),
        new HostScalar("TimelineIntersect", [("a", Arrows.Pulse), ("b", Arrows.Pulse)], Arrows.Pulse,
            (b, i) => Timeline.TimelineIntersect(Arrows.ReadPulse(b.Column(0), i), Arrows.ReadPulse(b.Column(1), i)), Arrows.Pulses),
        new HostScalar("TimelineRender", [("a", Arrows.Pulse)], StringType.Default,
            (b, i) => Timeline.TimelineRender(Arrows.ReadPulse(b.Column(0), i)), Arrows.Strings),
        new HostScalar("TkpProbConjunction", [("a", Arrows.Proofs), ("b", Arrows.Proofs)], Arrows.Proofs,
            (b, i) => Tkp.TkpProbConjunction(Arrows.ReadProofs(b.Column(0), i), Arrows.ReadProofs(b.Column(1), i)), Arrows.ProofLists),
        new HostScalar("TkpTop", [("proofs", Arrows.Proofs), ("k", Int64Type.Default)], Arrows.Proofs,
            (b, i) => Tkp.TkpTop(Arrows.ReadProofs(b.Column(0), i), ((Int64Array)b.Column(1)).GetValue(i)!.Value), Arrows.ProofLists),
        new HostScalar("TkpProbability", [("v", Arrows.Proofs)], DoubleType.Default,
            (b, i) => Tkp.TkpProbability(Arrows.ReadProofs(b.Column(0), i)), Arrows.Doubles),
    ];

    public static IEnumerable<IAggregateFunction> Aggregates =>
    [
        new HostAggregate<List<KeyValue>>("PulseAdd", Arrows.Pulse, Arrows.ReadPulse, static p => p, Timeline.PulseAdd, static p => p, Arrows.Pulses),
        new HostAggregate<List<KeyValue>>(
            "TimelineUnionAgg", Arrows.Pulse, Arrows.ReadPulse, Timeline.TimelineToPulse, Timeline.PulseConcat, Timeline.TimelineUnionFinalize, Arrows.Pulses),
        new HostAggregate<List<KeyValue>>("TimelineIntersectAgg", Arrows.Pulse, Arrows.ReadPulse, static p => p, Timeline.TimelineIntersect, static p => p, Arrows.Pulses),
        new HostAggregate<List<NamedValue>>("MergeKV", Arrows.NamedValues, Arrows.ReadNamed, static p => p, MergeKv.MergeKV, static p => p, Arrows.NamedLists),
    ];
}

/// <summary>A scalar function of a row's arguments, none NULL (a NULL argument gives NULL, as DuckDB's default for
/// the reference's compiled functions).</summary>
internal sealed class HostScalar(
    string name, (string Name, IArrowType Type)[] parameters, IArrowType result, Func<RecordBatch, int, object> compute, Func<IReadOnlyList<object?>, IArrowArray> column)
    : IScalarFunction
{
    public string Name => name;

    public Schema Parameters => new([.. parameters.Select(static p => new Field(p.Name, p.Type, nullable: true))], null);

    public Field Result => new(name, result, nullable: true);

    public bool IsVolatile => false;

    public IArrowArray Invoke(RecordBatch args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var values = new object?[args.Length];
        for (int i = 0; i < args.Length; i++)
        {
            bool anyNull = false;
            for (int c = 0; c < args.ColumnCount; c++)
            {
                anyNull |= args.Column(c).IsNull(i);
            }

            values[i] = anyNull ? null : compute(args, i);
        }

        return column(values);
    }
}

/// <summary>An aggregate as the reference builds one from a semigroup (<c>tools/make_aggregation.py</c>): each value
/// wrapped, the wrapped values combined, the result unwrapped; NULL rows skipped; NULL for a group without a
/// value.</summary>
internal sealed class HostAggregate<T>(
    string name,
    ListType type,
    Func<IArrowArray, int, T> read,
    Func<T, T> wrap,
    Func<T, T, T> combine,
    Func<T, T> unwrap,
    Func<IReadOnlyList<object?>, IArrowArray> column) : IAggregateFunction
    where T : class
{
    public string Name => name;

    public Schema Parameters => new([new Field("a", type, nullable: true)], null);

    public Field Result => new(name, type, nullable: true);

    private Func<IArrowArray, int, T> Read => read;

    private Func<T, T> Wrap => wrap;

    private Func<T, T, T> Join => combine;

    private Func<T, T> Unwrap => unwrap;

    private Func<IReadOnlyList<object?>, IArrowArray> Column => column;

    public IAggregateState CreateState() => new State(this);

    public IAggregateBinding Bind(ScalarBindArgs args) => new Binding(this);

    private sealed class Binding(HostAggregate<T> function) : IAggregateBinding
    {
        public Field Result => function.Result;

        public IAggregateState CreateState() => new State(function);

        // A list of structs, which the host's boxing does not build.
        public IArrowArray? FinalizeColumn(object?[] values) => function.Column(values);
    }

    private sealed class State(HostAggregate<T> function) : IAggregateState
    {
        private T? value;

        public void Update(RecordBatch args)
        {
            ArgumentNullException.ThrowIfNull(args);
            IArrowArray column = args.Column(0);
            for (int i = 0; i < args.Length; i++)
            {
                if (!column.IsNull(i))
                {
                    T wrapped = function.Wrap(function.Read(column, i));
                    value = value is null ? wrapped : function.Join(value, wrapped);
                }
            }
        }

        public void Combine(IAggregateState source)
        {
            if (source is State { value: { } other })
            {
                value = value is null ? other : function.Join(value, other);
            }
        }

        public object? Finalize() => value is null ? null : function.Unwrap(value);
    }
}

/// <summary>The extensions' values in Arrow: a pulse or timeline <c>STRUCT(arg DOUBLE, value DOUBLE)[]</c>, proofs
/// <c>STRUCT(facts STRUCT(predicate VARCHAR, args VARCHAR, probability DOUBLE)[])[]</c>, key-value lists
/// <c>STRUCT(arg VARCHAR, value DOUBLE)[]</c>.</summary>
internal static class Arrows
{
    public static readonly StructType KeyValueType = new([new Field("arg", DoubleType.Default, true), new Field("value", DoubleType.Default, true)]);

    public static readonly ListType Pulse = new(new Field("item", KeyValueType, true));

    public static readonly StructType FactType = new(
        [new Field("predicate", StringType.Default, true), new Field("args", StringType.Default, true), new Field("probability", DoubleType.Default, true)]);

    public static readonly StructType ProofType = new([new Field("facts", new ListType(new Field("item", FactType, true)), true)]);

    public static readonly ListType Proofs = new(new Field("item", ProofType, true));

    public static readonly StructType NamedValueType = new([new Field("arg", StringType.Default, true), new Field("value", DoubleType.Default, true)]);

    public static readonly ListType NamedValues = new(new Field("item", NamedValueType, true));

    public static double Double(IArrowArray array, int row) => ((DoubleArray)array).GetValue(row)!.Value;

    public static List<KeyValue> ReadPulse(IArrowArray array, int row) =>
        Elements(array, row, "pulse", static (s, i) => new KeyValue(Number(s, "arg", i), Number(s, "value", i)));

    public static List<NamedValue> ReadNamed(IArrowArray array, int row) =>
        Elements(array, row, "key-value list", static (s, i) => new NamedValue(Text(s, "arg", i), Number(s, "value", i)));

    public static List<Proof> ReadProofs(IArrowArray array, int row) =>
        Elements(array, row, "proof list", static (s, i) => new Proof(
            Elements(Child(s, "facts"), s.Offset + i, "proof", static (f, j) => new Fact(Text(f, "predicate", j), Text(f, "args", j), Number(f, "probability", j)))));

    public static IArrowArray Doubles(IReadOnlyList<object?> values)
    {
        var builder = new DoubleArray.Builder().Reserve(values.Count);
        foreach (object? v in values)
        {
            builder = v is double d ? builder.Append(d) : builder.AppendNull();
        }

        return builder.Build();
    }

    public static IArrowArray Strings(IReadOnlyList<object?> values)
    {
        var builder = new StringArray.Builder().Reserve(values.Count);
        foreach (object? v in values)
        {
            builder = v is string s ? builder.Append(s) : builder.AppendNull();
        }

        return builder.Build();
    }

    public static IArrowArray Pulses(IReadOnlyList<object?> values) =>
        Lists(Pulse, KeyValueType, values, static (IReadOnlyList<KeyValue> items) =>
        [
            Doubles(items, static e => e.Arg),
            Doubles(items, static e => e.Value),
        ]);

    public static IArrowArray NamedLists(IReadOnlyList<object?> values) =>
        Lists(NamedValues, NamedValueType, values, static (IReadOnlyList<NamedValue> items) =>
        [
            Strings(items, static e => e.Arg),
            Doubles(items, static e => e.Value),
        ]);

    public static IArrowArray ProofLists(IReadOnlyList<object?> values) =>
        Lists(Proofs, ProofType, values, static (IReadOnlyList<Proof> proofs) =>
        [
            Lists((ListType)ProofType.Fields[0].DataType, FactType, [.. proofs.Select(static p => (object?)p.Facts)], static (IReadOnlyList<Fact> facts) =>
            [
                Strings(facts, static f => f.Predicate),
                Strings(facts, static f => f.Args),
                Doubles(facts, static f => f.Probability),
            ]),
        ]);

    // The elements of row `row` of a list of structs, each read by `item` from the struct array and its index.
    private static List<TItem> Elements<TItem>(IArrowArray array, int row, string what, Func<StructArray, int, TItem> item)
    {
        var list = (ListArray)array;
        var values = (StructArray)list.Values;
        int start = list.ValueOffsets[row];
        int end = list.ValueOffsets[row + 1];
        var result = new List<TItem>(end - start);
        for (int i = start; i < end; i++)
        {
            if (values.IsNull(i))
            {
                throw new ArgumentException($"An element of a {what} is NULL.");
            }

            result.Add(item(values, i));
        }

        return result;
    }

    // A struct's child by name: its values are indexed by the struct's own offset plus the element's index.
    private static IArrowArray Child(StructArray s, string name) => s.Fields[((StructType)s.Data.DataType).GetFieldIndex(name)];

    private static double Number(StructArray s, string name, int i) =>
        ((DoubleArray)Child(s, name)).GetValue(s.Offset + i) ?? throw new ArgumentException($"A field {name} is NULL.");

    private static string Text(StructArray s, string name, int i) =>
        ((StringArray)Child(s, name)).GetString(s.Offset + i) ?? throw new ArgumentException($"A field {name} is NULL.");

    private static DoubleArray Doubles<TItem>(IReadOnlyList<TItem> items, Func<TItem, double> value)
    {
        var builder = new DoubleArray.Builder().Reserve(items.Count);
        foreach (TItem item in items)
        {
            builder.Append(value(item));
        }

        return builder.Build();
    }

    private static StringArray Strings<TItem>(IReadOnlyList<TItem> items, Func<TItem, string> value)
    {
        var builder = new StringArray.Builder().Reserve(items.Count);
        foreach (TItem item in items)
        {
            builder.Append(value(item));
        }

        return builder.Build();
    }

    // A list of structs: per row a list (or NULL), the structs' children made from all rows' items together.
    private static ListArray Lists<TItem>(ListType listType, StructType structType, IReadOnlyList<object?> values, Func<IReadOnlyList<TItem>, IArrowArray[]> children)
    {
        var offsets = new ArrowBuffer.Builder<int>(values.Count + 1);
        var validity = new ArrowBuffer.BitmapBuilder(values.Count);
        var items = new List<TItem>();
        int nulls = 0;
        offsets.Append(0);
        foreach (object? v in values)
        {
            if (v is IReadOnlyList<TItem> list)
            {
                items.AddRange(list);
                validity.Append(true);
            }
            else
            {
                validity.Append(false);
                nulls++;
            }

            offsets.Append(items.Count);
        }

        var structs = new StructArray(structType, items.Count, children(items), ArrowBuffer.Empty, 0);
        return new ListArray(listType, values.Count, offsets.Build(), structs, nulls == 0 ? ArrowBuffer.Empty : validity.Build(), nulls);
    }
}
