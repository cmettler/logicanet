"""What would fixing defect D1 (the scope leak between sibling aggregations, infer.py:691-694) change on the
corpora? Types every program twice, with the reference's WalkInitializingVariables and with one that gives each
combine its own copy of the enclosing scope, and compares outcome, signatures and the types of every node.

  python -X utf8 -B scope_fix_experiment.py [--mode duckdb|native] > out/scope_fix_duckdb.txt
"""
import argparse, collections, copy, hashlib, os, sys
sys.dont_write_bytecode = True
import dump_types as D
import corpus_types as C
import dump_types_corpus as DC
from parser_py import parse
from compiler import universe
from type_inference.research import infer, reference_algebra


def WalkInitializingVariablesFixed(node, get_type):
  def JogPredicate(node, table):
    found = []
    def Jog(node):
      if isinstance(node, list):
        for v in node:
          Jog(v)
      if isinstance(node, dict):
        if 'variable' in node:
          name = node['variable']['var_name']
          if name not in table:
            table[name] = {'the_type': reference_algebra.TypeReference('Any'), 'type_id': get_type()}
          node['type'] = table[name]
        for k in node:
          if k != 'type':
            if k != 'combine':
              Jog(node[k])
            else:
              found.append(node[k])
    Jog(node)
    for n in found:
      JogPredicate(n, dict(table))
  JogPredicate(node, {})


def Build(rules):
  try:
    program = universe.LogicaProgram(copy.deepcopy(rules))
  except infer.TypeErrorCaughtException as e:
    return 'type_error', D.Clean(e), None
  except Exception as e:  # pylint: disable=broad-except
    return 'other: %s' % type(e).__name__, None, None
  if not program.typing_engine:
    return 'untyped', None, None
  texts = collections.OrderedDict()
  for name, rule in program.rules:
    texts.setdefault(name, []).append(DC.RuleText(rule))
  return 'typed', None, texts


def SiblingsShareNames(rules):
  """Rules in which the leak can matter: a third (or later) sibling combine uses a local name of an earlier one
  from the second on."""
  count = 0
  def Variables(node, into, enter):
    if isinstance(node, list):
      for v in node:
        Variables(v, into, enter)
    elif isinstance(node, dict):
      if 'variable' in node:
        into.add(node['variable']['var_name'])
      for k, v in node.items():
        if k == 'type' or (k == 'combine' and not enter):
          continue
        Variables(v, into, enter)
  def Combines(node, found):
    if isinstance(node, list):
      for v in node:
        Combines(v, found)
    elif isinstance(node, dict):
      for k, v in node.items():
        if k == 'combine':
          found.append(v)
        elif k != 'type':
          Combines(v, found)
  def Check(scope_node, outer):
    nonlocal count
    siblings = []
    Combines(scope_node, siblings)
    own = set(outer)
    Variables(scope_node, own, False)
    seen_locals = set()
    for i, c in enumerate(siblings):
      names = set()
      Variables(c, names, False)
      local = names - own
      if i >= 2 and local & seen_locals:
        count += 1
      if i >= 1:
        seen_locals |= local
      Check(c, own)
  for r in rules:
    Check(r, set())
  return count


def main():
  ap = argparse.ArgumentParser()
  ap.add_argument('--mode', default='duckdb')
  args = ap.parse_args()
  os.chdir(D.LOGICA)
  tally = collections.Counter()
  original = infer.WalkInitializingVariables
  for corpus, rel, path in C.Programs():
    parse.TOO_MUCH = 'too much'
    rules = parse.ParseFile(open(path, encoding='utf-8').read())['rule']
    if args.mode == 'duckdb':
      rules = C.ForceDuckDb(rules)
    exposed = SiblingsShareNames(rules)
    a = Build(rules)
    if a[0] in ('untyped',) or a[0].startswith('other'):
      tally['not typed'] += 1
      continue
    infer.WalkInitializingVariables = WalkInitializingVariablesFixed
    try:
      b = Build(rules)
    finally:
      infer.WalkInitializingVariables = original
    if exposed:
      tally['programs with a third sibling aggregation reusing a local name'] += 1
    if a[0] != b[0]:
      tally['outcome changes'] += 1
      print('%s/%s: %s -> %s  %s' % (corpus, rel, a[0], b[0], (a[1] or b[1] or '').replace('\n', ' | ')[:200]))
    elif a[0] == 'type_error':
      tally['type error both' + ('' if a[1] == b[1] else ', other message')] += 1
      if a[1] != b[1]:
        print('%s/%s: other message' % (corpus, rel))
    elif a[2] == b[2]:
      tally['typed, identical'] += 1
    else:
      tally['typed, node types differ'] += 1
      names = [n for n in a[2] if a[2][n] != b[2].get(n)]
      print('%s/%s: node types differ in %s' % (corpus, rel, names[:8]))
  for k, v in sorted(tally.items()):
    print('%5d  %s' % (v, k))


if __name__ == '__main__':
  main()
