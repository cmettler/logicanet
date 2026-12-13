"""Which built-in signatures does typing the DuckDB library change? (The library defines ->, =, ArgMin, ...,
whose heads are unified with the built-in cells themselves.)"""
import sys
sys.dont_write_bytecode = True
import dump_types as D
from parser_py import parse
from compiler import universe
from type_inference.research import types_of_builtins, reference_algebra as ra

def Shape(signatures):
  """Signature texts plus the classes of cells shared between fields and between built-ins."""
  root = lambda t: (lambda r: id(r))(Root(t))
  def Root(t):
    while isinstance(t.target, ra.TypeReference):
      t = t.target
    return t
  texts = {p: ', '.join('%s: %s' % (k, D.TypeText(v)) for k, v in s.items()) for p, s in signatures.items()}
  groups = {}
  for p, s in signatures.items():
    for k, v in s.items():
      if Root(v).target == 'Any':
        groups.setdefault(root(v), []).append('%s.%s' % (p, k))
  return texts, sorted(sorted(g) for g in groups.values() if len(g) > 1)

fresh_text, fresh_groups = Shape(types_of_builtins.TypesOfBultins())
program = universe.LogicaProgram(parse.ParseFile('@Engine("duckdb");\nT(1);')['rule'])
names = set(types_of_builtins.TypesOfBultins())
after_text, after_groups = Shape({p: s for p, s in program.predicate_signatures.items() if p in names})
print('built-ins: %d' % len(names))
for p in sorted(names):
  if fresh_text[p] != after_text[p]:
    print('changed  %-12s %s   ->   %s' % (p, fresh_text[p], after_text[p]))
print('cells shared between Any fields, fresh: %d groups; after the library: %d groups' % (
    len(fresh_groups), len(after_groups)))
for g in fresh_groups:
  print('  fresh:', ' '.join(g))
for g in after_groups:
  print('  after:', ' '.join(g))
library = D.LibraryNames()
print('library predicates that are built-ins:', sorted(library & names))
