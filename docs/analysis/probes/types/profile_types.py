"""Profiles the reference's type inference on one program: where the time goes inside RunTypechecker, and how
much of it the per-rule pass (TypeInferenceForStructure) adds when a predicate is compiled.

  python -X utf8 -B profile_types.py <file.l> [Predicate]
"""
import cProfile, io, os, pstats, sys, time
sys.dont_write_bytecode = True
import dump_types as D
from parser_py import parse
from compiler import universe
from type_inference.research import infer, reference_algebra

path = os.path.abspath(sys.argv[1])
pred = sys.argv[2] if len(sys.argv) > 2 else None
os.chdir(D.LOGICA)
rules = parse.ParseFile(open(path, encoding='utf-8').read())['rule']

counts = {}
def Count(module, name):
  original = getattr(module, name)
  def Wrapper(*a, **k):
    counts[name] = counts.get(name, 0) + 1
    return original(*a, **k)
  setattr(module, name, Wrapper)
for name in ['Unify', 'VeryConcreteType', 'RenderType', 'UnifyFriendlyRecords']:
  Count(reference_algebra, name)
for name in ['Walk']:
  Count(infer, name)
copies = [0]
original_copy = reference_algebra.TypeStructureCopier.CopyTypeReference
def CopyTypeReference(self, t):
  copies[0] += 1
  return original_copy(self, t)
reference_algebra.TypeStructureCopier.CopyTypeReference = CopyTypeReference
structure = [0, 0.0]
original_structure = infer.TypeInferenceForStructure.PerformInference
def PerformInference(self):
  start = time.perf_counter()
  try:
    return original_structure(self)
  finally:
    structure[0] += 1
    structure[1] += time.perf_counter() - start
infer.TypeInferenceForStructure.PerformInference = PerformInference

profile = cProfile.Profile()
start = time.perf_counter()
profile.enable()
program = universe.LogicaProgram(rules)
profile.disable()
built = time.perf_counter() - start
print('rules: %d (typed program), LogicaProgram(): %.2fs (under the profiler)' % (len(program.rules), built))
print('calls during construction:', dict(counts), 'CopyTypeReference:', copies[0])
out = io.StringIO()
stats = pstats.Stats(profile, stream=out)
stats.sort_stats('cumulative').print_stats(
    'RunTypechecker|InferTypes|PerformInference|CollectTypes|SearchTypeErrors|UnfoldRecursion|RunMakes|'
    'ParseFile|BuildDependencies|BuildComplexities|InitTypes|MindBuiltinFieldTypes|IterateInference|'
    'UpdateTypes|BuildUdfs|deepcopy|ExtractColumnClasses|CompilePlans')
lines = [l for l in out.getvalue().splitlines() if l.strip() and ('{' in l or '(' in l) and 'function calls' not in l]
print('\n'.join(l[:150] for l in lines[:26]))
if pred:
  for k in list(counts):
    counts[k] = 0
  copies[0] = 0
  start = time.perf_counter()
  sql = program.FormattedPredicateSql(pred)
  print('compiling %s: %.2fs, of which TypeInferenceForStructure %d times, %.2fs; SQL %d characters' % (
      pred, time.perf_counter() - start, structure[0], structure[1], len(sql)))
  print('calls during compilation:', dict(counts), 'CopyTypeReference:', copies[0])
