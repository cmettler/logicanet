# show.py <file.l> <Pred> [--cli] [--flags k=v,...] [--no-force] [--cap N]
# Prints what the reference hands DuckDB for one goal (preamble, every statement, the goal's SELECT) and the rows:
# through Concertina on the Python client (duckdb 1.5.2) and, with --cli, the same plan by resultlib.ModelRun on the
# DuckDB 2.0.1 CLI. Stop files go to out/tmp.
import argparse, os, sys, json
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..'))
import resultlib as rl
from resultlib import parse, universe, concertina_lib

ap = argparse.ArgumentParser()
ap.add_argument('file'); ap.add_argument('pred')
ap.add_argument('--cli', action='store_true'); ap.add_argument('--flags'); ap.add_argument('--no-force', action='store_true')
ap.add_argument('--cap', type=int); ap.add_argument('--no-sql', action='store_true')
a = ap.parse_args()
here = os.path.dirname(os.path.abspath(__file__))
text = open(a.file, encoding='utf-8').read()
rules = parse.ParseFile(text, import_root=rl.REPO)['rule']
if not a.no_force:
  rl.ForceDuckDb(rules)
flags = dict(kv.split('=', 1) for kv in a.flags.split(',')) if a.flags else None
try:
  program = universe.LogicaProgram(rules, user_flags=flags)
  program.FormattedPredicateSql(a.pred)
except Exception as e:
  print('COMPILE ERROR %s: %s' % (type(e).__name__, rl.Clean(e)))
  sys.exit(0)
e = program.execution
rl.Redirect(e, os.path.join(here, 'out', 'tmp'))
plan = rl.PlanOf(e, a.pred)
if not a.no_sql:
  for p in plan['preambles']:
    print('-- PREAMBLE'); print(p)
  for n in plan['nodes']:
    print('-- NODE %s (%s) requires %s' % (n['name'], n['type'], n['requires'])); print(n['sql'])
  for name, it in plan['iterations'].items():
    print('-- ITERATION %s %s' % (name, json.dumps(it)))
for label, make in (('python', rl.PythonConnection), ('cli', (lambda: rl.CliConnection(cwd=os.path.join(here, 'out'))) if a.cli else None)):
  if make is None:
    continue
  c = make()
  try:
    results, runs = rl.ModelRun(plan, c, cap=a.cap)
    header, types, rows = results[a.pred]
    print('-- RESULT on %s %s: %s' % (label, c.version, list(zip(header, types))))
    for r in rows:
      print('  ', json.dumps(r, ensure_ascii=False))
    print('-- runs', dict(runs))
  except Exception as ex:
    print('-- ERROR on %s %s: %s: %s' % (label, c.version, type(ex).__name__, rl.Clean(ex)[:700]))
  finally:
    c.close()
