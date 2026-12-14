# cli_time.py: what the DuckDB 2.0.1 CLI driven as a process costs as a test host: every plan of the results oracle
# (out/results, key "plan") run by resultlib.ModelRun, one CLI process per goal. Prints the verdicts and the times.
import collections, glob, json, os, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..'))
import resultlib as rl
root = os.path.join(rl.HERE, 'out', 'results')
tally = collections.Counter(); spawn = run = 0.0; statements = 0; goals = 0
for f in sorted(glob.glob(os.path.join(root, '**', '*.json'), recursive=True)):
  rel = os.path.relpath(f, root).replace('\\', '/')
  if rel == 'manifest.json' or rel.startswith(('tmp/', 'cwd/')):
    continue
  d = json.load(open(f, encoding='utf-8'))
  for g in d.get('goals') or [d]:
    if g.get('outcome') != 'ok' or 'plan' not in g:
      continue
    goals += 1
    t0 = time.time()
    c = rl.CliConnection(cwd=os.path.join(root, 'cwd'))
    t1 = time.time()
    try:
      results, runs = rl.ModelRun(g['plan'], c)
      h, t, rows = results[g['goal']]
      statements += sum(runs.values())
      tally[rl.CompareRows(g['rows'], rows, t, g['ordered'])] += 1
    except Exception as e:
      tally['ERROR'] += 1
    finally:
      c.close()
    spawn += t1 - t0; run += time.time() - t1
print('cli %s: goals %d, node executions %d, %s' % (rl.CLI_201, goals, statements, dict(tally)))
print('process start (incl. version query): %.1f s total, %.0f ms per goal; statements: %.1f s' % (spawn, 1000 * spawn / goals, run))
