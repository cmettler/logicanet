"""Wall time of the reference's per-rule passes for one predicate, one wrapper per pass (no cProfile).

  python -X utf8 -B profile_passes.py <file.l> <Pred>
"eliminate" counts every ElliminateInternalVariables call (the rule's own and one per injected callee);
"inject" is RunInjections including the extraction and elimination of the callees.
"""
import collections, os, sys, time
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import cqlib
from compiler import universe, rule_translate
from type_inference.research import infer
path, pred = sys.argv[1], sys.argv[2]
text = open(path, encoding='utf-8').read()
if os.path.abspath(path).replace('\\', '/').lower().startswith(cqlib.LOGICA.lower()):
  os.chdir(cqlib.LOGICA)
t = time.perf_counter(); rules = cqlib.Parse(text); t1 = time.perf_counter()
program = universe.LogicaProgram(rules); t2 = time.perf_counter()
times = collections.Counter(); counts = collections.Counter()
def Timed(owner, name, key):
  original = getattr(owner, name)
  def W(*a, **k):
    counts[key] += 1; t = time.perf_counter()
    try: return original(*a, **k)
    finally: times[key] += time.perf_counter() - t
  setattr(owner, name, W)
Timed(rule_translate.RuleStructure, 'ElliminateInternalVariables', 'eliminate')
Timed(infer.TypeInferenceForStructure, 'PerformInference', 'types (TypeInferenceForStructure)')
Timed(universe.LogicaProgram, 'RunInjections', 'inject (incl. callee extract + eliminate)')
Timed(universe.LogicaProgram, 'SingleRuleSql', 'SingleRuleSql (rules and combines, nested)')
t3 = time.perf_counter(); sql = program.FormattedPredicateSql(pred); t4 = time.perf_counter()
print('parse %.2f s, LogicaProgram %.2f s, compile %s %.2f s, sql %d bytes' % (t1 - t, t2 - t1, pred, t4 - t3, len(sql)))
for k in times:
  print('  %-45s %5d calls %7.2f s' % (k, counts[k], times[k]))
