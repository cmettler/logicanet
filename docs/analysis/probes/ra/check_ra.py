# check_ra.py <dump dir>: counts over the output of dump_ra.py (report 10 §7).
import collections, json, os, re, sys
root = sys.argv[1]
programs = collections.Counter(); goals = collections.Counter(); msgs = collections.Counter()
plac = collections.Counter(); ol = collections.Counter(); tables = collections.Counter(); loops = collections.Counter()
shape = collections.Counter(); refs = collections.Counter(); how = collections.Counter()
biggest = (0, None); most_ctes = (0, None); order_errors = []; ext_grounds = 0; files = 0
for dp, dn, fn in os.walk(root):
  for f in sorted(fn):
    if f == 'manifest.json':
      continue
    files += 1
    d = json.load(open(os.path.join(dp, f), encoding='utf-8'))
    programs[d['outcome']] += 1
    for p in d.get('predicates', []):
      plac[p.get('placement')] += 1
      plac['injectable'] += bool(p.get('injectable'))
      plac['rules>1'] += p['rules'] > 1
      plac['distinct'] += p['distinct']
      ol['order_by'] += 'order_by' in p
      ol['limit'] += 'limit' in p
      ol['order_by and limit'] += 'order_by' in p and 'limit' in p
      if p.get('table'):
        t = p['table']
        own = p['ref'].replace('Init(', 'State(').replace('Step(', 'State(')
        tables['own name' if isinstance(t['name'], dict) and t['name']['of'] == own else
               'another predicate\'s table' if isinstance(t['name'], dict) else 'named by the user'] += 1
        tables['copy: ' + (t['copy'] if t['copy'] in (None, 'stop') else 'file').__str__()] += 1
        tables['overwrite: false'] += not t['overwrite']
    ext_grounds += len(d.get('external', []))
    for l in d.get('loops', []):
      if 'error' in l:
        loops['error'] += 1
        continue
      loops[l['style']] += 1
      loops[l['style'] + ', with stop'] += bool(l['stop'])
      loops['with cadence'] += bool(l['cadence'])
      loops['python plan (neural, socratic)'] += l['python_plan']
      loops['fixpoint detection'] += any(s.startswith('Converged') for s in l['steps'])
      loops['in a functor copy'] += '#f' in l['ref']
      loops['steps'] += len(l['steps'])
    for g in d.get('goals', []):
      if g['outcome'] != 'ok':
        goals[g['type']] += 1
        m = re.sub(r'\s+', ' ', g['message'])[:64]
        m = re.sub(r'variables: .*', 'variables: ...', m)
        m = re.sub(r'Predicate \S+ is ordered by columns \S+', 'Predicate P is ordered by columns C', m)
        m = re.sub(r'not determined for .*', 'not determined for ...', m)
        msgs[m] += 1
        continue
      goals['ok'] += 1
      if isinstance(g['order'], dict):
        order_errors.append(f + ':' + g['goal'])
      st = g['statements']
      n_tables = sum(1 for s in st if s['kind'] == 'table')
      shape['one statement'] += len([s for s in st if s['kind'] != 'external']) == 1
      shape['with tables'] += n_tables > 0
      shape['with loops'] += bool(g['loops'])
      shape['with external tables'] += any(s['kind'] == 'external' for s in st)
      shape['with closure-only statements'] += bool(g.get('closure'))
      shape['with nil rules'] += bool(g.get('nil'))
      shape['statements'] += len(st)
      shape['tables'] += n_tables
      shape['externals'] += sum(1 for s in st if s['kind'] == 'external')
      shape['ctes'] += sum(len(s.get('ctes', [])) for s in st)
      shape['loops'] += len(g['loops'])
      for s in st:
        refs[re.sub(r'\(.*', '', s['ref']) if '(' in s['ref'] else 'predicate'] += 1
      for r in g['reads'].values():
        for _, h in r:
          how[h] += 1
      if len(st) > biggest[0]:
        biggest = (len(st), f + ':' + g['goal'])
      c = max([len(s.get('ctes', [])) for s in st] + [0])
      if c > most_ctes[0]:
        most_ctes = (c, f + ':' + g['goal'])
P = lambda title, c: print('%s: %s' % (title, ', '.join('%s %s' % (v, k) for k, v in sorted(c.items(), key=lambda kv: str(kv[0])))))
print('files: %d' % files)
P('programs', programs)
P('predicates', plac)
P('order/limit', ol)
P('tables', tables)
print('grounds without rules (external tables with a name): %d' % ext_grounds)
P('loops', loops)
P('goals', goals)
P('goal plans', shape)
P('statement kinds', refs)
P('reads by placement', how)
print('largest plan: %d statements (%s); longest WITH list: %d (%s)' % (biggest + most_ctes))
print('goals Concertina cannot schedule: %d %s' % (len(order_errors), order_errors))
print('goal errors:')
for m, n in msgs.most_common():
  print('  %4d %s' % (n, m))
