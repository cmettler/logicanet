"""Summarises a dump made by dump_cq.py: outcomes, errors by message, and what differs between the phases of
recursive members.

  python -X utf8 -B check_cq.py out/dump_cq [--errors] [--phases] [--list-phase-diffs]
"""
import collections
import json
import os
import re
import sys

root = sys.argv[1]
manifest = json.load(open(os.path.join(root, 'manifest.json'), encoding='utf-8'))
files = manifest['files']


def Load(e):
  return json.load(open(os.path.join(root, e['corpus'], e['path'] + '.json'), encoding='utf-8'))


def Strip(node, drop=('t', 'text')):
  if isinstance(node, list):
    return [Strip(n, drop) for n in node]
  if isinstance(node, dict):
    return {k: Strip(v, drop) for k, v in node.items() if k not in drop}
  return node


def Rename(node, origin, keep_phase):
  """Machinery names -> member names (or member@phase)."""
  def N(p):
    if p in origin:
      who, phase = origin[p]
      return '%s@%s' % (who, phase) if keep_phase else who
    return p
  if isinstance(node, list):
    return [Rename(n, origin, keep_phase) for n in node]
  if isinstance(node, dict):
    r = {}
    for k, v in node.items():
      if k in ('p', 'head') and isinstance(v, str):
        r[k] = N(v)
      else:
        r[k] = Rename(v, origin, keep_phase)
    return r
  return node


def Walk(node, f):
  if isinstance(node, list):
    for n in node:
      Walk(n, f)
  elif isinstance(node, dict):
    f(node)
    for v in node.values():
      Walk(v, f)


outcomes = collections.Counter(e['outcome'] for e in files)
print('programs: %d; %s' % (len(files), ', '.join('%d %s' % (n, k) for k, n in sorted(outcomes.items()))))
print('library: %s' % dict(collections.Counter(str(e['library']) for e in files)))
print('recursive (unfolded): %d' % sum(1 for e in files if e['recursive']))
rules = collections.Counter()
for e in files:
  for k, n in e['rules'].items():
    rules[k] += n
print('rules compiled (library left out where standard): %d; %s' % (
    sum(rules.values()), ', '.join('%d %s' % (n, k) for k, n in sorted(rules.items()))))
print('predicates: %d' % sum(e['predicates'] for e in files))
size = 0
for dirpath, _, names in os.walk(root):
  for n in names:
    size += os.path.getsize(os.path.join(dirpath, n))
print('dump size: %.1f MiB in %d files' % (size / 2**20, len(files) + 2))
slow = sorted(files, key=lambda e: -e['seconds'])[:5]
print('slowest: ' + '; '.join('%s %.1f s' % (e['path'], e['seconds']) for e in slow))
print('total seconds (compile only): %.0f' % sum(e['seconds'] for e in files))

errors = collections.defaultdict(list)
pred_errors = collections.defaultdict(list)
shape = collections.Counter()
combines = collections.Counter()
phase_stats = collections.Counter()
phase_examples = collections.defaultdict(list)
programs_with_rule_errors = set()
user_rule_tally = collections.Counter()

for e in files:
  if e['outcome'] not in ('typed', 'untyped'):
    continue
  d = Load(e)
  origin = d.get('origin', {})
  for p in d['predicates']:
    c = p['compile']
    if c['outcome'] == 'error':
      m = re.sub(r'\s+', ' ', c['message'])[:150]
      pred_errors[(c['type'], m)].append((e['path'], p['name']))
    for r in p['rules']:
      if 'error' in r:
        programs_with_rule_errors.add(e['path'])
        m = re.sub(r'\s+', ' ', r['error']['message'])
        errors[(r['error']['stage'], r['error']['type'], m[:110])].append((e['path'], p['name']))
      def Count(node):
        if 'tables' in node and 'select' in node:
          shape['structures'] += 1
          shape['tables'] += len(node['tables'])
          shape['unnest'] += len(node['unnest'])
          shape['where'] += len(node['where'])
          shape['distinct'] += bool(node['distinct'])
          shape['group keys'] += len(node.get('group', []))
        if 'combine' in node:
          combines['combines'] += 1
          if node['combine'] is None:
            combines['inside ~ (not compiled)'] += 1
          elif node['combine'].get('nil'):
            combines['nil'] += 1
        for k in ('col', 'unnest'):
          if k in node and isinstance(node[k], list) and node[k] and isinstance(node[k][0], int) and node[k][0] > 0:
            combines['correlated references (up >= 1)'] += 1
            if node[k][0] > 1:
              combines['references two or more levels up'] += 1
        if 'var' in node and isinstance(node['var'], str):
          combines['free variables left'] += 1
      Walk(r, Count)

  # ---- phases (socratic recursion is out of scope: its final is a copy rule)
  if not origin:
    continue
  if any(c.get('socratic') for c in d['recursion']):
    phase_stats[('programs with socratic recursion (left out)', '', '')] += 1
    continue
  phase_stats[('programs', '', '')] += 1
  by = collections.defaultdict(lambda: collections.defaultdict(list))
  for p in d['predicates']:
    if p['name'] in origin:
      who, phase = origin[p['name']]
      by[who][phase].extend(p['rules'])
  styles = {}
  for c in d['recursion']:
    for m in c['members']:
      styles[m] = c['style']
  for who, phases in by.items():
    style = styles.get(who, '?')
    def Key(rs, types, keep_phase=False):
      drop = ('text',) if types else ('t', 'text')
      return sorted(json.dumps(Rename(Strip(r, drop), origin, keep_phase), sort_keys=True) for r in rs)
    pairs = []
    if style == 'diamond':
      pairs = [('template', 'step'), ('step', 'final')]
    else:
      levels = sorted((p for p in phases if p.startswith('level')), key=lambda p: int(p[5:]))
      pairs = [('template', levels[-1])] if levels else []
      pairs += [(levels[i], levels[i + 1]) for i in range(len(levels) - 1)]
      if levels:
        pairs.append((levels[-1], 'final'))
    for a, b in pairs:
      if a not in phases or b not in phases:
        phase_stats[(style, '%s vs %s' % (a if not a.startswith('level') else 'level i', b if not b.startswith('level') else 'level i+1'), 'missing')] += 1
        continue
      la = a if not a.startswith('level') else ('level 0' if a == 'level0' else 'level i')
      lb = b if not b.startswith('level') else ('level 1' if a == 'level0' else 'level i+1')
      label = '%s vs %s' % (la, lb)
      if Key(phases[a], True) == Key(phases[b], True):
        verdict = 'same with types'
      elif Key(phases[a], False) == Key(phases[b], False):
        verdict = 'same shape, types differ'
      else:
        verdict = 'shape differs'
        ka = [json.loads(k) for k in Key(phases[a], False)]
        kb = [json.loads(k) for k in Key(phases[b], False)]
        why = 'other'
        if len(ka) != len(kb):
          why = 'number of rules'
        elif any(('error' in x) != ('error' in y) or bool(x.get('nil')) != bool(y.get('nil')) for x, y in zip(ka, kb)):
          why = 'nil or error'
        elif any(len(x.get('tables', [])) != len(y.get('tables', [])) for x, y in zip(ka, kb)):
          why = 'number of tables (injection)'
        verdict += ': ' + why
        phase_examples[(style, label, verdict)].append('%s %s' % (e['path'], who))
      phase_stats[(style, label, verdict)] += 1

print()
print('structures: %s' % dict(shape))
print('combines:   %s' % dict(combines))
print('programs with at least one rule error: %d' % len(programs_with_rule_errors))
print()
print('rule errors by (stage, type, message): count, programs, example')
for k, v in sorted(errors.items(), key=lambda kv: (kv[0][0] or '', -len(kv[1]))):
  programs = sorted({p for p, _ in v})
  print('  %-9s %-18s %5d rules %4d programs | %s | e.g. %s %s' % (k[0], k[1], len(v), len(programs), k[2], v[0][0], v[0][1]))
print()
print('phases of recursive members (rules compared as multisets, machinery names mapped to members):')
for k, n in sorted(phase_stats.items()):
  print('  %-10s %-22s %-45s %5d' % (k[0], k[1], k[2], n))
if '--list-phase-diffs' in sys.argv:
  for k, v in sorted(phase_examples.items()):
    print(' ', k)
    for x in v[:40]:
      print('     ', x)
