"""Cost of the per-rule passes on one program: times, call counts, and how often each rule is compiled.

  python -X utf8 -B profile_cq.py <file.l> <Pred> [--profile]
"""
import collections, cProfile, os, pstats, sys, time, io
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import cqlib
from compiler import universe, rule_translate
from type_inference.research import infer

path, pred = sys.argv[1], sys.argv[2]
text = open(path, encoding='utf-8').read()
if os.path.abspath(path).replace('\\', '/').lower().startswith(cqlib.LOGICA.lower()):
  os.chdir(cqlib.LOGICA)
t0 = time.perf_counter()
rules = cqlib.Parse(text)
t1 = time.perf_counter()
program = universe.LogicaProgram(rules)
t2 = time.perf_counter()

counts = collections.Counter()
times = collections.Counter()
per_rule = collections.Counter()
def Timed(owner, name, key):
  original = getattr(owner, name)
  def Wrapper(*a, **k):
    counts[key] += 1
    t = time.perf_counter()
    try:
      return original(*a, **k)
    finally:
      times[key] += time.perf_counter() - t
  setattr(owner, name, Wrapper)
  return original
orig_single = universe.LogicaProgram.SingleRuleSql
def Single(self, rule, allocator=None, external_vocabulary=None, is_combine=False, must_not_be_nil=False):
  counts['SingleRuleSql (combine)' if is_combine else 'SingleRuleSql (rule)'] += 1
  if not is_combine:
    per_rule[id(rule)] += 1
  return orig_single(self, rule, allocator, external_vocabulary, is_combine, must_not_be_nil)
universe.LogicaProgram.SingleRuleSql = Single
Timed(rule_translate, 'ExtractRuleStructure', 'ExtractRuleStructure (incl. callees)')
Timed(universe.LogicaProgram, 'RunInjections', 'RunInjections (incl. extract of callees)')
Timed(rule_translate.RuleStructure, 'ElliminateInternalVariables', 'ElliminateInternalVariables')
Timed(infer.TypeInferenceForStructure, 'PerformInference', 'TypeInferenceForStructure')

pr = cProfile.Profile() if '--profile' in sys.argv else None
t3 = time.perf_counter()
if pr: pr.enable()
try:
  sql = program.FormattedPredicateSql(pred)
except Exception as e:
  sql = ''
  print('ERROR', type(e).__name__, cqlib.Clean(e)[:300])
if pr: pr.disable()
t4 = time.perf_counter()
distinct_rules = len(per_rule)
print('parse %.2f s; LogicaProgram %.2f s (unfold, functors, library, whole-program types); compile %s: %.2f s; sql %d bytes' % (
    t1 - t0, t2 - t1, pred, t4 - t3, len(sql)))
print('program rules: %d; rules compiled: %d distinct, %d compilations (max %d for one rule)' % (
    len(program.rules), distinct_rules, sum(per_rule.values()), max(per_rule.values() or [0])))
for k in sorted(counts):
  print('  %-45s %8d calls %8.3f s' % (k, counts[k], times.get(k, 0)))
if pr:
  s = io.StringIO()
  pstats.Stats(pr, stream=s).sort_stats('cumulative').print_stats(28)
  print('\n'.join(l[:150] for l in s.getvalue().split('\n')[4:44]))
