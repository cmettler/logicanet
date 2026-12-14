# portal_type.py: does the type of a loop's empty initial state change the result? Takes the reference's plan of
# duckdb_diamond_fixpoint_tc_test (results oracle), runs it as it is, and with the initial state's sample literals
# `0 AS col` replaced by CAST(NULL AS DOUBLE) (the type rung 4 / PsqlType gives a Num), CAST(NULL AS BIGINT), and by
# an untyped NULL, on the DuckDB 2.0.1 CLI.
import copy, json, os, re, sys
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..'))
import resultlib as rl
d = json.load(open(os.path.join(rl.HERE, 'out', 'results', 'golden', 'duckdb_diamond_fixpoint_tc_test.json'), encoding='utf-8'))
for label, repl in (('as the reference prints it: 0', None), ('CAST(NULL AS DOUBLE)', 'CAST(NULL AS DOUBLE)'),
                    ('CAST(NULL AS BIGINT)', 'CAST(NULL AS BIGINT)'), ('NULL', 'NULL')):
  plan = copy.deepcopy(d['plan'])
  if repl:
    for n in plan['nodes']:
      if n['name'].endswith('_portal'):
        n['sql'] = re.sub(r'\b0 AS (col\d)', repl + r' AS \1', n['sql'])
  c = rl.CliConnection()
  try:
    results, runs = rl.ModelRun(plan, c)
    h, t, rows = results['Test']
    print('%-32s types %s rows %d first %s runs %s same as oracle: %s' % (label, t, len(rows), rows[0], sum(runs.values()),
          rl.CompareRows(d['rows'], rows, t, True) if t == d['types'] else 'TYPES DIFFER (%s)' % rl.CompareRows(d['rows'], rows, t, True)))
  except Exception as e:
    print('%-32s ERROR %s' % (label, rl.Clean(e)[:200]))
  finally:
    c.close()
