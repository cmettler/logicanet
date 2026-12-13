"""Do the copies of one recursive rule get different types? For every diamond recursion in the corpora the
reference types each rule of P three times: as P_ROne (recursive calls unknown), as P_diamond (recursive calls
read the portals: every column Any) and as P (recursive calls read P_diamond or P of an earlier member).
This compares the types of the expression nodes of the three copies.

  python -X utf8 -B phase_differences.py [--mode native|duckdb]
"""
import argparse, collections, os, re, sys
sys.dont_write_bytecode = True
import dump_types as D
import corpus_types as C
import recursion_experiment as R
from parser_py import parse
from compiler import universe

ap = argparse.ArgumentParser()
ap.add_argument('--mode', default='duckdb')
args = ap.parse_args()
os.chdir(D.LOGICA)
programs = components = 0
tally = collections.Counter()
examples = []
for corpus, rel, path in C.Programs():
  parse.TOO_MUCH = 'too much'
  try:
    rules = parse.ParseFile(open(path, encoding='utf-8').read())['rule']
    if args.mode == 'duckdb':
      rules = C.ForceDuckDb(rules)
    program = universe.LogicaProgram(rules)
  except BaseException:
    continue
  if not program.typing_engine:
    continue
  rules_of = collections.OrderedDict()
  for name, rule in program.rules:
    rules_of.setdefault(name, []).append(rule)
  found = False
  recursive = program.annotations.annotations.get('@Recursive', {})
  if any(v.get('mode') == 'socratic' for v in recursive.values()):
    continue  # socratic: the final P is a copy rule, not a copy of P's rules
  for name in list(rules_of):
    if name + '_diamond' in rules_of and name + '_ROne' in rules_of:
      found = True
      components += 1
      sig = lambda n: R.SignatureText(program.predicate_signatures[n])
      a, b, c = sig(name + '_ROne'), sig(name + '_diamond'), sig(name)
      tally['signature ROne %s diamond' % ('==' if a == b else '!=')] += 1
      tally['signature diamond %s final' % ('==' if b == c else '!=')] += 1
      sa = sorted(R.Skeleton(r) for r in rules_of[name + '_ROne'])
      sb = sorted(R.Skeleton(r) for r in rules_of[name + '_diamond'])
      sc = sorted(R.Skeleton(r) for r in rules_of[name])
      tally['nodes ROne %s diamond' % ('==' if sa == sb else '!=')] += 1
      tally['nodes diamond %s final' % ('==' if sb == sc else '!=')] += 1
      if b != c or sb != sc:
        examples.append((corpus + '/' + rel, name, b, c))
  programs += found
print('programs with a diamond: %d; predicates P with P_ROne, P_diamond and P: %d' % (programs, components))
for k, n in sorted(tally.items()):
  print('%5d  %s' % (n, k))
for e in examples[:30]:
  print('  %s  %s\n      diamond: %s\n      final:   %s' % e)
