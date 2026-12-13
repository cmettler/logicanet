"""Over integration_tests/duckdb_*.l: compiles Test and reports what TypeInferenceForStructure adds to the type
definitions of the whole-program pass, and whether it raises errors the whole-program pass did not."""
import glob, os, sys, time
sys.dont_write_bytecode = True
import dump_types as D
from parser_py import parse
from compiler import universe
from type_inference.research import infer

os.chdir(D.LOGICA)
total = added = failed = 0
calls = [0, 0.0]
original = infer.TypeInferenceForStructure.PerformInference
def PerformInference(self):
  start = time.perf_counter()
  try:
    return original(self)
  finally:
    calls[0] += 1
    calls[1] += time.perf_counter() - start
infer.TypeInferenceForStructure.PerformInference = PerformInference
for path in sorted(glob.glob('integration_tests/duckdb_*.l')):
  parse.TOO_MUCH = 'too much'
  try:
    program = universe.LogicaProgram(parse.ParseFile(open(path, encoding='utf-8').read())['rule'])
  except BaseException as e:
    print('%-55s does not build: %s' % (path, type(e).__name__))
    continue
  if 'Test' not in program.defined_predicates or not program.typing_engine:
    continue
  total += 1
  before = list(program.required_type_definitions)
  try:
    program.FormattedPredicateSql('Test')
  except infer.TypeErrorCaughtException as e:
    failed += 1
    print('%-55s type error at compile: %s' % (path, D.Clean(e).splitlines()[-1][:100]))
    continue
  except BaseException as e:
    print('%-55s does not compile: %s %s' % (path, type(e).__name__, D.Clean(e)[:80]))
    continue
  new = [d for d in program.required_type_definitions if d not in before]
  if new:
    added += 1
    print('%-55s adds %s' % (path, new))
print('programs compiled: %d; with definitions added by the per-rule pass: %d; type errors only at compile: %d' % (
    total, added, failed))
print('TypeInferenceForStructure ran %d times, %.2fs' % tuple(calls))
