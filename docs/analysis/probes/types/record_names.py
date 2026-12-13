"""Verifies the logicarecord<n> naming: n = int(md5(rendered type as UTF-8).hexdigest()[:16], 16) % 10**9."""
import hashlib, sys
sys.dont_write_bytecode = True
import dump_types as D
from type_inference.research import infer, reference_algebra as ra

def Name(rendered):
  return 'logicarecord%d' % (int(hashlib.md5(rendered.encode()).hexdigest()[:16], 16) % 1000000000)

cases = [
  ra.ClosedRecord({}),
  ra.ClosedRecord({'r': ra.OpenRecord({})}),
  ra.ClosedRecord({'a': 'Time'}),
  ra.ClosedRecord({'predicate': 'Str', 'args': ['Str']}),
  ra.ClosedRecord({'model_id': 'Num', 'model': [ra.ClosedRecord({'predicate': 'Str', 'args': ['Str']})]}),
  ra.ClosedRecord({'a': 'Num', 'b': 'Str'}),
  ra.OpenRecord({'b': 'Str', 'a': 'Num'}),
  ra.ClosedRecord({1: 'Str', 0: 'Num', 'c': 'Bool', 10: 'Num', 2: 'Num', 'cast': 'Num', 'Z': 'Num', '_x': 'Num'}),
  ra.ClosedRecord({'é': 'Num'}),
]
collector = infer.TypeCollector([], 'duckdb')
for t in cases:
  rendered = ra.RenderType(t)
  assert infer.RecordTypeName(rendered) == Name(rendered)
  print('%-28s %s' % (Name(rendered), rendered))
  print('    duckdb: %s' % collector.PsqlType(t))
# The definition text.
rule = {'x': {'type': {'the_type': cases[7]}}, 'y': {'type': {'the_type': ['Num']}}, 'z': {'type': {'the_type': 'Any'}},
        'w': {'type': {'the_type': [cases[5]]}}, 'v': {'type': {'the_type': ra.ClosedRecord({'a': 'Any'})}}}
c = infer.TypeCollector([rule], 'duckdb')
c.CollectTypes()
print(repr(c.typing_preamble))
print(rule['x']['type'].keys(), rule['y']['type'], rule['z']['type'], rule['w']['type'], rule['v']['type'])
print('psql_type_cache', c.psql_type_cache)
