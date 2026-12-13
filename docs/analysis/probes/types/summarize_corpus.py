"""Summarises out/corpus_<mode>.json (written by corpus_types.py)."""
import collections, json, sys
for mode in sys.argv[1:] or ['native', 'duckdb']:
  r = json.load(open('out/corpus_%s.json' % mode, encoding='utf-8'))
  print('==', mode, len(r), 'programs')
  print(' outcomes:', dict(collections.Counter(v['outcome'] for v in r.values())))
  print(' engines typed:', dict(collections.Counter(v.get('engine') for v in r.values() if v['outcome'] == 'typed')))
  print(' engines untyped:', dict(collections.Counter(v.get('engine') for v in r.values() if v['outcome'] == 'untyped')))
  t = sorted(((v['seconds'], v['walks'], k, v.get('rules')) for k, v in r.items()), reverse=True)
  print(' typing seconds in total %.1f, Walk calls %d' % (sum(x[0] for x in t), sum(x[1] for x in t)))
  for x in t[:8]:
    print('    %6.2fs %9d walks %5s rules  %s' % (x[0], x[1], x[3], x[2]))
  for k, v in r.items():
    if v['outcome'] not in ('typed', 'untyped'):
      print('   ', v['outcome'], k, '::', (v.get('message') or '').replace('\n', ' | ')[:260])
