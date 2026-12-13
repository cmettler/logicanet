"""Collects, over every rule of the typed programs of a corpus, the insertion order of the keys of each
dictionary node. infer.Walk visits a node's keys in that order, and TypeErrorChecker reports by Walk order.

  python -X utf8 -B key_orders.py [files...]      (default: integration_tests/*.l that build)
"""
import collections, glob, os, sys
sys.dont_write_bytecode = True
LOGICA = os.environ.get('LOGICA_ROOT', 'D:/repos/logica')
sys.path.insert(0, LOGICA)
from parser_py import parse
from compiler import universe

orders = collections.Counter()
def Visit(node):
  if isinstance(node, list):
    for v in node: Visit(v)
  elif isinstance(node, dict):
    orders[tuple(k for k in node if not isinstance(node[k], (int,)) or True)] += 1
    for k, v in node.items():
      if k != 'type':
        Visit(v)

files = sys.argv[1:] or sorted(glob.glob(LOGICA + '/integration_tests/*.l'))
os.chdir(LOGICA)
ok = bad = 0
for f in files:
  parse.TOO_MUCH = 'too much'
  try:
    rules = parse.ParseFile(open(f, encoding='utf-8').read())['rule']
    program = universe.LogicaProgram(rules)
    ok += 1
  except BaseException as e:
    bad += 1
    continue
  for _, r in program.rules:
    Visit(r)
print('programs built: %d, failed: %d' % (ok, bad))
for keys, n in sorted(orders.items(), key=lambda kv: (sorted(map(str, kv[0])), kv[0])):
  if any(isinstance(k, int) for k in keys): continue
  print('%7d  %s' % (n, ', '.join(keys)))
