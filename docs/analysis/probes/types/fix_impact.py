"""Which corpus programs would the recommended fixes touch? Reads the prototype oracle's dump.

  D2/D5  an accepted program has a node whose record type holds a conflict (rendered type contains '!=')
  D3     the program defines a predicate named like a built-in
  D12    a predicate has a rule whose head has fewer fields than its signature

  python -X utf8 -B fix_impact.py out/dump_duckdb
"""
import collections, glob, json, os, re, sys
sys.dont_write_bytecode = True
import dump_types as D
from type_inference.research import types_of_builtins
builtins = set(types_of_builtins.TypesOfBultins())
library = D.LibraryNames()
base = sys.argv[1]
found = collections.defaultdict(list)
typed = 0
for path in sorted(glob.glob(os.path.join(base, '**', '*.l.json'), recursive=True)):
  r = json.load(open(path, encoding='utf-8'))
  rel = os.path.relpath(path, base).replace('\\', '/')
  if r['outcome'] != 'typed':
    continue
  typed += 1
  heads = collections.OrderedDict()
  for name, text in r['rules']:
    if re.search(r'"rendered_type": "[^"]*!=', text):
      found['D2/D5 conflict inside an accepted type'].append(rel)
    rule = json.loads(text)[0]
    heads.setdefault(name, []).append([fv['field'] for fv in rule['head']['record']['field_value']])
  if any(name in builtins and name[0] != '@' for name in heads):
    found['D3 defines a predicate named like a built-in'].append(
        '%s (%s)' % (rel, ', '.join(n for n in heads if n in builtins)))
  signature = {name: [f for f, _ in fields] for name, fields, _ in r['signatures']}
  for name, field_lists in heads.items():
    if name[0] == '@' or name not in signature:
      continue
    want = set(signature[name])
    for fields in field_lists:
      got = set('#%d' % f if isinstance(f, int) else f for f in fields)
      if got < want:
        found['D12 a rule with fewer fields than the signature'].append('%s (%s)' % (rel, name))
        break
print('typed programs: %d' % typed)
for k in ['D2/D5 conflict inside an accepted type', 'D3 defines a predicate named like a built-in',
          'D12 a rule with fewer fields than the signature']:
  v = sorted(set(found[k]))
  print('%s: %d' % (k, len(v)))
  for x in v[:12]:
    print('    ' + x)
