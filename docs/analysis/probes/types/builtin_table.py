"""Prints types_of_builtins.TypesOfBultins() as a table, naming the cells that are shared inside a signature
(type variables). Cells shared between different built-ins (x is one cell for 20 of them) are shown with the
same letter; the sharing between built-ins has no effect on calls, because each call copies its signature."""
import sys
sys.dont_write_bytecode = True
import dump_types as D
from type_inference.research import types_of_builtins, reference_algebra as ra

table = types_of_builtins.TypesOfBultins()
names = {}
def Root(t):
  while isinstance(t, ra.TypeReference) and isinstance(t.target, ra.TypeReference):
    t = t.target
  return t
counts = {}
def Count(t):
  t = Root(t)
  if isinstance(t, ra.TypeReference):
    counts[id(t)] = counts.get(id(t), 0) + 1
    Count(t.target)
  elif isinstance(t, list):
    for e in t: Count(e)
  elif isinstance(t, dict):
    for v in t.values(): Count(v)
for sig in table.values():
  for v in sig.values():
    Count(v)
letters = iter('xyzuvwabcdefgh')
def Text(t):
  t = Root(t)
  if isinstance(t, ra.TypeReference):
    inner = t.target
    if inner in ('Any', 'Singular') and counts[id(t)] > 1:
      if id(t) not in names:
        names[id(t)] = next(letters)
      return names[id(t)] + (':Singular' if inner == 'Singular' else '')
    if counts[id(t)] > 1 and not isinstance(inner, str):
      return Text(inner)
    return Text(inner)
  if isinstance(t, str):
    return t
  if isinstance(t, list):
    return '[%s]' % ', '.join(Text(e) for e in t)
  if isinstance(t, dict):
    body = ', '.join('%s: %s' % (k, Text(v)) for k, v in t.items())
    return '{%s%s}' % (body, (', ...' if body else '...') if isinstance(t, ra.OpenRecord) else '')
  return repr(t)
groups = {}
for p, sig in table.items():
  args = ', '.join(('%s' % Text(v)) if isinstance(k, int) else '%s: %s' % (k, Text(v))
                   for k, v in sig.items() if k != 'logica_value')
  value = Text(sig['logica_value']) if 'logica_value' in sig else '-'
  groups.setdefault('(%s) = %s' % (args, value), []).append(p)
for shape, ps in groups.items():
  print('| %s | `%s` |' % (' '.join('`%s`' % p for p in ps), shape.replace('|', '\\|')))
print(len(table), 'built-ins;', 'cells named:', len(names))
