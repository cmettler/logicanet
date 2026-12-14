"""Shows the rules of one recursive member in two phases, from a dump_cq.py dump, with machinery names mapped
to member@phase and types left out.

  python -X utf8 -B phase_diff.py out/dump_cq <corpus path> <member> [phaseA phaseB]
"""
import json, os, sys
root, path, member = sys.argv[1:4]
want = sys.argv[4:6]
for corpus in ['parse', 'quirks']:
  f = os.path.join(root, corpus, path + '.json')
  if os.path.exists(f):
    d = json.load(open(f, encoding='utf-8'))
origin = d['origin']
def N(p):
  return '%s@%s' % tuple(origin[p]) if p in origin else p
def T(e):
  if isinstance(e, list): return '[%s]' % ', '.join(T(x) for x in e)
  if not isinstance(e, dict): return str(e)
  if 'col' in e: return 't%s%s.%s' % (e['col'][1], "^%d" % e['col'][0] if e['col'][0] else '', e['col'][2])
  if 'unnest' in e: return 'u%s%s' % (e['unnest'][1], "^%d" % e['unnest'][0] if e['unnest'][0] else '')
  if 'num' in e: return e['num']
  if 'str' in e: return json.dumps(e['str'])
  if 'call' in e: return '%s(%s)' % (e['call'], ', '.join('%s: %s' % (f, T(x)) for f, x in e['args']))
  if 'record' in e: return '{%s}' % ', '.join('%s: %s' % (f, T(x)) for f, x in e['record'])
  if 'field' in e: return '%s.%s' % (T(e['field'][0]), e['field'][1])
  if 'list' in e: return '[%s]' % ', '.join(T(x) for x in e['list'])
  if 'combine' in e: return 'SUB{%s}' % S(e['combine']) if e['combine'] else 'SUB{~}'
  if 'if' in e: return 'if(%s else %s)' % ('; '.join('%s -> %s' % (T(c), T(t)) for c, t in e['if']), T(e['else']))
  return json.dumps({k: v for k, v in e.items() if k != 't'})
def S(r):
  if r.get('nil'): return 'NIL'
  if 'tables' not in r: return 'ERROR ' + r['error']['message'][:80]
  return '%s <- FROM %s%s WHERE %s SELECT %s%s' % (
      N(r['head']), ', '.join('%s(%s)' % (N(t['p']), ','.join(map(str, t['fields']))) for t in r['tables']) or '-',
      ''.join(', UNNEST %s' % T(u) for u in r['unnest']),
      ' AND '.join(T(w) for w in r['where']) or '-',
      ', '.join('%s=%s' % (f, T(x)) for f, x in r['select']),
      ' GROUP BY %s' % r['group'] if r['distinct'] else '')
phases = {}
for p in d['predicates']:
  if p['name'] in origin and origin[p['name']][0] == member:
    phases.setdefault(origin[p['name']][1], []).extend(p['rules'])
for ph in (want or sorted(phases)):
  print('---', ph)
  for r in phases.get(ph, []):
    print('  ', S(r)[:700])
