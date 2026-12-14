# plan.py <file.l> <Pred>[,<Pred>...] [--sql] [--run] [--flags k=v,...] [--force-duckdb]
# Prints, for a goal: where every table reference was placed, the unions, the plan (nodes, requires, order of
# statements, iterations), and with --run the order of executions, the stop checks and the result.
import argparse
import json
import sys

import ralib
from common import concertina_lib

ap = argparse.ArgumentParser()
ap.add_argument('file')
ap.add_argument('predicates')
ap.add_argument('--sql', action='store_true')
ap.add_argument('--run', action='store_true')
ap.add_argument('--events', action='store_true')
ap.add_argument('--flags', default='')
ap.add_argument('--force-duckdb', action='store_true')
ap.add_argument('--max-rows', type=int, default=40)
args = ap.parse_args()
flags = dict(kv.split('=', 1) for kv in args.flags.split(',') if kv)
try:
  program = ralib.Load(args.file, user_flags=flags or None, force_duckdb=args.force_duckdb)
except Exception as e:  # pylint: disable=broad-except
  print('BUILD ERROR %s: %s' % (type(e).__name__, ralib.Clean(e)))
  sys.exit(0)
executions = []
for predicate in args.predicates.split(','):
  try:
    recorder, execution, sql = ralib.Compile(program, predicate)
  except Exception as e:  # pylint: disable=broad-except
    print('COMPILE ERROR for %s: %s: %s' % (predicate, type(e).__name__, ralib.Clean(e)))
    continue
  executions.append(execution)
  print('== goal %s' % predicate)
  print('placement:')
  for table, kind in recorder.placement.items():
    name = execution.table_to_defined_table_map.get(table, '')
    print('  %-32s %-16s %s' % (table, kind, name))
  print('reads per statement:')
  for statement, reads in recorder.reads.items():
    print('  %-32s %s' % (statement, ', '.join('%s:%s' % r for r in reads)))
  print('with lists:')
  for statement, deps in execution.table_to_with_dependencies.items():
    if deps:
      print('  %-32s %s' % (statement, ', '.join(deps)))
  print('predicates compiled (times; rules, nil, distinct, order_by, limit):')
  for name, u in recorder.unions.items():
    print('  %-32s x%d rules=%d nil=%d distinct=%s order_by=%s limit=%s' % (
        name, recorder.compiles[name], u['rules'], u['nil'], u['distinct'], u['order_by'], u['limit']))
  if args.events:
    for e in recorder.events:
      print('  event', e)
  if args.sql:
    print('-- formatted sql')
    print(sql)
if not executions:
  sys.exit(0)
config, preambles, iterations, finals = ralib.Plan(executions)
print('== plan')
for node in sorted(config, key=lambda n: n['name']):
  print('  %-28s %-12s requires %s' % (node['name'], node['type'], sorted(node['requires'])))
for name, it in iterations.items():
  print('  iteration %s: %s' % (name, json.dumps({k: v for k, v in it.items() if k != 'plan'})))


class Dry(object):
  def Run(self, action):
    pass

  def RunPlan(self, *a, **k):
    return {}


c = concertina_lib.Concertina(config, Dry(), display_mode='silent', iterations=iterations)
print('  order: %s' % ' '.join(c.actions_to_run))
print('  requires after UnderstandIterations: %s' % {k: sorted(v) for k, v in sorted(c.action_requires.items()) if v})
if args.sql:
  for node in sorted(config, key=lambda n: n['name']):
    if node['action'].get('sql'):
      print('-- node %s\n%s' % (node['name'], node['action']['sql']))
if args.run:
  results, log, runs, _ = ralib.Trace(executions)
  print('== run')
  print('  executions: %s' % ralib.Compress(log))
  print('  counts: %s' % dict(ralib.RunCounts(log)))
  fired = [e for e in log if e[0] == 'stop?' and e[4]]
  if fired:
    print('  stop first seen: %s after run %d' % (fired[0][1], fired[0][2]))
    print('  stop seen by: %s' % ', '.join('%s@%d' % (e[1], e[2]) for e in fired))
  for predicate, (header, rows) in results.items():
    print('  result %s %s: %d rows' % (predicate, header, len(rows)))
    for r in sorted(rows, key=repr)[:args.max_rows]:
      print('    %s' % (r,))
