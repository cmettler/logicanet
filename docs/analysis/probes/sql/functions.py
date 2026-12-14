# functions.py [--only RE]: every built-in the reference prints for DuckDB, one tiny program each. For each case:
# the SQL of the goal (the expression only, where it can be cut out), and the rows or the error on the Python client
# (duckdb 1.5.2) and on the DuckDB 2.0.1 CLI. Output: one block per case; a summary table at the end.
import os, re, sys, json
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..'))
import resultlib as rl
from resultlib import parse, universe

L = 'x in [3, 1, 2, 2]'
CASES = [
  # --- operators
  ('+ - *', 'Test(a: 1 + 2 * 3, b: (1 + 2) * 3, c: 7 - 2 - 1, d: 2 * 3 / 4, e: -2 + 5, f: 10 - (4 - 1));'),
  ('/', 'Test(a: 7 / 2, b: 6 / 3, c: 1 / 0, d: 1.0 / 3);'),
  ('%', 'Test(a: 7 % 3, b: -7 % 3, c: 7.5 % 2);'),
  ('% by zero', 'Test(a: 7 % 0);'),
  ('^', 'Test(a: 2 ^ 10, b: 2 ^ 0.5, c: 2 ^ 3 ^ 2);'),
  ('++ strings', 'Test(a: "a" ++ "b", b: "a" ++ ToString(1), c: "a" ++ null);'),
  ('++ lists', 'Test(a: [1] ++ [2, 3]);'),
  ('comparisons', 'Test(a: 1 == 1, b: 1 != 2, c: 1 < 2, d: 2 <= 2, e: "a" < "b", f: 1 == 1.0, g: null == null);'),
  ('&& || !', 'Test(a: (1 < 2) && (2 < 3), b: (1 > 2) || (2 < 3), c: !(1 < 2), d: (1 < 2) && !(2 < 1) || false);'),
  ('unary minus', 'Test(a: -x, b: -(x + 1), c: 3 - -x) :- x == 2;'),
  ('in expression', 'Test(a: 1 in [1, 2], b: 3 in [1, 2], c: "a" in ["a"], d: x in [1]) :- x == 1;'),
  ('is null', 'Test(a: x is null, b: x is not null, c: IsNull(x)) :- x == 1;'),
  ('if', 'Test(a: (if 1 > 2 then "a" else if 2 > 1 then "b" else "c"), b: (if x > 0 then 1 else 0)) :- x == 5;'),
  ('if of records', 'Test(a: (if x > 0 then {p: 1, q: "y"} else {p: 2, q: "n"}).q) :- x == 5;'),
  ('record field', 'Test(a: r.p, b: r.q.z) :- r == {p: 1, q: {z: "deep"}};'),
  ('record literal field', 'Test(a: {p: 1, q: 2}.q);'),
  ('element', 'Test(a: l[0], b: l[2], c: l[5], d: Element(l, 1)) :- l == [10, 20, 30];'),
  ('-> arrow', 'Test(a: 1 -> "x");'),
  # --- casts and scalars
  ('ToString', 'Test(a: ToString(1), b: ToString(1.5), c: ToString(1 / 2), d: ToString([1, 2]), e: ToString(true));'),
  ('ToInt64', 'Test(a: ToInt64("12"), b: ToInt64(1.5), c: ToInt64(2.5), d: ToInt64(7 / 2));'),
  ('ToUInt64', 'Test(a: ToUInt64("12"));'),
  ('ToFloat64', 'Test(a: ToFloat64("1.5"), b: ToFloat64(1));'),
  ('Cast', 'Test(a: Cast("12", "BIGINT"), b: Cast(1.7, "INTEGER"), c: TryCast("x", "INTEGER"));'),
  ('Cast to record', 'Test(a: Cast({p: 1, q: "x"}, {p: Num, q: Str}));'),
  ('Format', 'Test(a: Format("%d-%s", 1, "x"), b: Format("%.2f", 1 / 3));'),
  ('Format %s number', 'Test(a: Format("%s", 1.5));'),
  ('Least Greatest', 'Test(a: Least(1, 2, 3), b: Greatest(1, 2.5), c: Least("a", "b"));'),
  ('Log Exp Sqrt', 'Test(a: Log(1), b: Exp(0), c: Sqrt(4), d: Abs(-2), e: Round(2.5), f: Floor(2.5), g: Ceil(2.1), h: Sign(-3));'),
  ('Log(0)', 'Test(a: Log(0));'),
  ('trig', 'Test(a: Cos(0), b: Sin(0), c: Pow(2, 3), d: Mod(7, 3), e: Div(7, 2));'),
  ('Rand', 'Test(a: Rand() < 2);'),
  ('Coalesce If Nullif', 'Test(a: Coalesce(null, 1), b: If(1 < 2, "y", "n"), c: Nullif(1, 1), d: Ifnull(null, 2));'),
  ('Like', 'Test(a: Like("abc", "a%"), b: Like("abc", "b%"));'),
  ('strings', 'Test(a: Length("héllo"), b: Upper("a"), c: Lower("A"), d: Substr("hello", 2, 3), e: Replace("aXa", "X", "-"), f: Trim("  a "), g: StartsWith("abc", "ab"), h: EndsWith("abc", "bc"), i: Concat("a", "b"), j: Reverse("abc"), k: Strpos("abc", "c"));'),
  ('Split Join', 'Test(a: Split("a,b", ","), b: Join(["a", "b"], "-"), c: Join(Split("a,b,c", ","), ""));'),
  ('regexp', 'Test(a: RegexpExtract("ab12", "[0-9]+"), b: RegexpReplace("ab12", "[0-9]", "#"), c: RegexpContains("ab12", "[0-9]"));'),
  ('Chr Ord', 'Test(a: Chr(65), b: Ord("A"));'),
  ('Md5 hashes', 'Test(a: Md5("a"), b: Fingerprint("a"), c: NaturalHash("a"), d: UniformHash("a") < 1, e: NormalHash("a") < 10, f: FarmFingerprint("a"));'),
  ('ToJsonString', 'Test(a: ToJsonString({p: 1}));'),
  ('RecordAsJson', 'Test(a: RecordAsJson({p: 1, q: [1, 2]}));'),
  ('JsonExtract', "Test(a: JsonExtract('{\"p\": 1}', \"$.p\"), b: JsonExtractScalar('{\"p\": \"x\"}', \"$.p\"));"),
  ('Error', 'Test(a: Error("boom"));'),
  ('SqlExpr', 'Test(a: SqlExpr("lower({x}) || {y}", {x: "AB", y: "!"}));'),
  ('SqlExpr struct braces', 'Test(a: SqlExpr("{{p: {x}}}", {x: 1}));'),
  ('FlagValue', '@DefineFlag("f", "v\'1"); Test(a: FlagValue("f"), b: "${f}");'),
  ('PrintToConsole', 'Test(a: 1) :- PrintToConsole("hi");'),
  ('TypeRepr via predicate literal', 'P(a: 1); Test(a: P);'),
  # --- lists
  ('Size Range RangeOf', 'Test(a: Size([1, 2]), b: Range(3), c: Size("abc"));'),
  ('RangeOf', 'Test(a: RangeOf(["a", "b"]));'),
  ('Sort', 'Test(a: Sort([3, 1, 2]));'),
  ('Unique', 'Test(a: Unique([3, 1, 3]));'),
  ('Concat lists', 'Test(a: ArrayConcat([1], [2]));'),
  ('ArrayLength ArrayToString', 'Test(a: ArrayLength([1, 2]), b: ArrayToString(["a", "b"], ","));'),
  ('Range float', 'Test(a: Range(2.0));'),
  ('Element of Range', 'Test(a: Range(5)[2]);'),
  ('unnest in body', 'Test(x, y) :- x in [1, 2], y in Range(x);'),
  ('nested unnest of records', 'Test(a: r.p) :- r in [{p: 1}, {p: 2}];'),
  ('empty list', 'Test(a: l) :- l == [], l ~ [Num];'),
  ('ReadFile', 'Test(a: ReadFile("nope.txt").size);'),
  # --- time
  ('CurrentTimestamp', 'Test(a: CurrentTimestamp() is not null);'),
  ('ToTime Epoch', 'Test(a: ToTime("2020-01-02 03:04:05"), b: Epoch(ToTime("2020-01-02")), c: TimeDiffSeconds(ToTime("2020-01-02"), ToTime("2020-01-01")));'),
  ('TimeAdd', 'Test(a: TimeAdd(ToTime("2020-01-02"), 1.5));'),
  ('DateAddDay', 'Test(a: DateAddDay("2020-01-02", 3));'),
  ('DateDiffDay', 'Test(a: DateDiffDay("2020-01-05", "2020-01-02"));'),
  ('TimestampAddDays', 'Test(a: TimestampAddDays(ToTime("2020-01-02"), 3));'),
  ('ParseTimestamp FormatTimestamp', 'Test(a: ParseTimestamp("%Y-%m-%d", "2020-01-02"), b: FormatTimestamp("%Y", ToTime("2020-01-02")));'),
  ('DateTrunc Date', 'Test(a: DateTrunc(ToTime("2020-01-02 03:04:05"), "day"), b: Date(ToTime("2020-01-02 03:04:05")));'),
  # --- aggregates in a head
  ('agg +=', 'Test(a? += x) distinct :- %s;' % L),
  ('agg Sum Avg', 'Test(a? Sum= x, b? Avg= x) distinct :- %s;' % L),
  ('agg Count', 'Test(a? Count= x, b? ExactCount= x) distinct :- %s;' % L),
  ('agg Max Min', 'Test(a? Max= x, b? Min= x) distinct :- %s;' % L),
  ('agg List', 'Test(a? List= x) distinct :- %s;' % L),
  ('agg Set', 'Test(a? Set= x) distinct :- %s;' % L),
  ('agg 1=', 'Test(a? 1= x) distinct :- %s;' % L),
  ('agg AnyValue', 'Test(a? AnyValue= x) distinct :- %s;' % L),
  ('agg SomeValue', 'Test(a? SomeValue= x) distinct :- %s;' % L),
  ('agg Median', 'Test(a? Median= x) distinct :- %s;' % L),
  ('agg ArgMin ArgMax', 'Test(a? ArgMin= x -> y, b? ArgMax= x -> y) distinct :- x in ["p", "q", "r"], y == Length(x) + (if x == "q" then 5 else 0);'),
  ('agg ArgMin tie', 'Test(a? ArgMin= x -> 1) distinct :- x in ["p", "q", "r"];'),
  ('agg ArgMaxK ArgMinK', 'Test(a? ArgMaxK= (x -> x), b? ArgMinK= (x -> x)) distinct :- %s;' % L.replace('[3, 1, 2, 2]', '[3, 1, 2]') + ' # no limit arg'),
  ('agg ArgMaxK(k)', 'Test(a: ArgMaxK{x -> x :- %s}) ;' % L),
  ('ArgMaxK with limit', 'Top(x) = ArgMaxK(x -> x, 2);\nTest(a? Top= x) distinct :- x in [3, 1, 2];'),
  ('agg Array', 'Test(a? Array= x -> ToString(x)) distinct :- x in [3, 1, 2];'),
  ('agg ++= strings', 'Test(a? ++= x) distinct :- x in ["a", "b"];'),
  ('agg ++= lists', 'Test(a? ++= l) distinct :- l in [{v: [1]}, {v: [2, 3]}].v;'),
  ('agg StringAgg', 'Test(a? StringAgg= x) distinct :- x in ["a", "b"];'),
  ('agg MergeList', 'Test(a? MergeList= r.v) distinct :- r in [{v: [1]}, {v: [2, 3]}];'),
  ('agg LogicalOr', 'Test(a? LogicalOr= (x > 2), b? LogicalAnd= (x > 2)) distinct :- %s;' % L),
  ('agg Countif', 'Test(a? Countif= (x > 1)) distinct :- %s;' % L),
  ('agg ApproxCountDistinct', 'Test(a? ApproxCountDistinct= x) distinct :- %s;' % L),
  ('agg with key', 'Test(k: x %% 2, a? += x, l? List= x) distinct :- %s;' % L),
  ('agg over nothing', 'Test(a? += x, b? List= x, c? Count= x) distinct :- %s, x > 9;' % L),
  ('agg literal key', 'Test(k: 1, s: "s", a? += x) distinct :- %s;' % L),
  # --- combines
  ('combine Sum', 'Test(a: Sum{x :- %s});' % L),
  ('combine +=', 'Test(a) :- a += (x :- %s);' % L),
  ('combine List', 'Test(a: List{x :- %s});' % L),
  ('combine over nothing', 'Test(a: Sum{x :- %s, x > 9}, b: List{x :- %s, x > 9}, c: Count{x :- %s, x > 9});' % (L, L, L)),
  ('combine correlated', 'T(1); T(2); T(3);\nTest(x, s: Sum{y :- T(y), y <= x}) :- T(x);'),
  ('negation', 'T(1); T(2); U(2);\nTest(x) :- T(x), ~U(x);'),
  ('negation of null row', 'T(1); T(null); U(null);\nTest(x) :- T(x), ~U(x);'),
  ('analytic', 'T(1, "a"); T(2, "a"); T(3, "b");\nTest(x, g, c? Aggr= CumulativeSum(x, [g], [x])) distinct :- T(x, g);'),
  ('@CompileAsUdf', '@CompileAsUdf(F);\nF(x:) = x * 2 + 1;\nTest(a: F(x: 3));'),
  ('user function', 'F(x) = x * 2 + 1;\nTest(a: F(F(3)));'),
  ('UniqueNumber', 'Test(a: UniqueNumber() > 0);'),
]


def Run(connection, plan, goal):
  import threading
  timer = threading.Timer(20, connection.interrupt)
  timer.daemon = True
  timer.start()
  try:
    results, _ = rl.ModelRun(plan, connection)
    h, t, rows = results[goal]
    return 'ok', (list(zip(h, t)), rows)
  except Exception as e:  # pylint: disable=broad-except
    return 'ERROR', rl.Clean(e).strip().split('\n')[0][:200]
  finally:
    timer.cancel()


def main():
  only = sys.argv[sys.argv.index('--only') + 1] if '--only' in sys.argv else None
  here = os.path.dirname(os.path.abspath(__file__))
  summary = []
  for name, text in CASES:
    if only and not re.search(only, name):
      continue
    print('=' * 100)
    print('## %s' % name)
    print(text)
    try:
      rules = parse.ParseFile(text)['rule']
      program = universe.LogicaProgram(rules)
      sql = program.FormattedPredicateSql('Test')
      e = program.execution
      rl.Redirect(e, os.path.join(here, 'out', 'tmp'))
      plan = rl.PlanOf(e, 'Test')
    except Exception as ex:  # pylint: disable=broad-except
      msg = rl.Clean(ex).strip()
      print('-- COMPILE ERROR %s: %s' % (type(ex).__name__, msg[-400:]))
      summary.append((name, 'compile error', '', msg.split('\n')[-1][:110]))
      continue
    final = [n['sql'] for n in plan['nodes'] if n['type'] == 'final'][0]
    udfs = [d for d in getattr(program, 'custom_udf_definitions', {}).values()]
    for u in udfs:
      print('-- UDF: ' + ' '.join(u.split()))
    print('-- SQL: ' + final.replace('\n', '\n   '))
    out = {}
    for label, make in (('1.5.2', rl.PythonConnection), ('2.0.1', lambda: rl.CliConnection(cwd=os.path.join(here, 'out')))):
      c = make()
      try:
        out[label] = Run(c, plan, 'Test')
      finally:
        c.close()
      status, value = out[label]
      print('-- %s: %s %s' % (label, status, value if status != 'ok' else '%s %s' % (json.dumps(value[1], ensure_ascii=False)[:300], [t for _, t in value[0]])))
    a, b = out['1.5.2'], out['2.0.1']
    if a[0] == 'ok' and b[0] == 'ok':
      types = [rl.ParseType(t) if t != '"NULL"' else ('atom', 'INTEGER') for _, t in b[1][0]]
      try:
        same = rl.CompareRows(a[1][1], b[1][1], [t if t != '"NULL"' else 'INTEGER' for _, t in b[1][0]], False)
      except Exception as ex:  # pylint: disable=broad-except
        same = 'compare error %s' % ex
      note = '' if same in ('same', 'float') else 'ROWS DIFFER BETWEEN VERSIONS (%s)' % same
    else:
      note = (a[1] if a[0] != 'ok' else '') if a[0] == b[0] else 'VERSIONS DIFFER: 1.5.2 %s / 2.0.1 %s: %s' % (a[0], b[0], (a[1] if a[0] != 'ok' else b[1]))
    summary.append((name, a[0], b[0], note if isinstance(note, str) else str(note)))
  print('=' * 100)
  print('SUMMARY')
  for name, a, b, note in summary:
    print('%-32s %-14s %-6s %s' % (name, a, b, note[:150]))


if __name__ == '__main__':
  main()
