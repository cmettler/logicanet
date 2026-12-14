# golden_check.py [--only REGEX] [--write DIR]
# Which golden files of integration_tests/ can be a results oracle for a DuckDB-only port?
#
# Reads integration_tests/run_tests.py (the RunTest calls: name, src, golden, predicate, use_concertina,
# duckify_psql, user_flags, import_root), keeps the tests whose program runs on DuckDB (an @Engine("duckdb"), no
# @Engine at all, or "psql" rewritten to "duckdb" by duckify_psql), runs each the way the test does
#   use_concertina:  plan through Concertina, rows by fetchall, ArtisticTable(header, rows)
#   else:            one script through connection.sql(sql).df(), DataframeAsArtisticTable
# and compares the text with the golden file. Stop files go to out/tmp; nothing is written into D:\repos.
# With --write DIR it also stores header and rows as JSON (what a rung-7 test would compare with).
import argparse
import ast
import collections
import json
import os
import re
import sys

import ralib
from parser_py import parse
from compiler import universe
from common import concertina_lib
from common import sqlite3_logica

ROOT = ralib.REPO


def Calls():
  tree = ast.parse(open(os.path.join(ROOT, 'integration_tests', 'run_tests.py'), encoding='utf-8').read())
  result = []
  for node in ast.walk(tree):
    if isinstance(node, ast.Call) and getattr(node.func, 'id', None) == 'RunTest':
      try:
        args = [ast.literal_eval(a) for a in node.args]
        kwargs = {k.arg: ast.literal_eval(k.value) for k in node.keywords}
      except ValueError:
        continue  # the generic forwarding call inside RunTest itself, loops over names
      if not args and 'name' not in kwargs:
        continue
      name = args[0] if args else kwargs['name']
      d = {'name': name, 'src': kwargs.get('src') or name + '.l', 'golden': kwargs.get('golden') or name + '.txt',
           'predicate': kwargs.get('predicate') or 'Test', 'use_concertina': kwargs.get('use_concertina', False),
           'duckify_psql': kwargs.get('duckify_psql', False), 'user_flags': kwargs.get('user_flags'),
           'import_root': kwargs.get('import_root'), 'line': node.lineno}
      result.append(d)
      if not d['duckify_psql'] and name.startswith('psqld_'):
        result.append(dict(d, name='duck_' + name, golden=d['golden'].replace('_test', '_duck_test'),
                           use_concertina=True, duckify_psql=True))
  return sorted(result, key=lambda d: d['line'])


def RunOne(t):
  import duckdb
  src = os.path.join(ROOT, 'integration_tests', t['src'])
  text = open(src, encoding='utf-8').read()
  if t['duckify_psql']:
    text = text.replace('"psql"', '"duckdb"')
  import_root = t['import_root']
  if import_root is None:
    import_root = ROOT
  elif isinstance(import_root, str):
    import_root = os.path.join(ROOT, import_root)
  else:
    import_root = [os.path.join(ROOT, r) for r in import_root]
  rules = parse.ParseFile(text, import_root=import_root)['rule']
  engines = [r for r in rules if r['head']['predicate_name'] == '@Engine']
  engine = (engines[0]['head']['record']['field_value'][0]['value']['expression']['literal']['the_string']['the_string']
            if engines else 'duckdb')
  if engine != 'duckdb':
    return 'other_engine', engine, None
  program = universe.LogicaProgram(rules, user_flags=None if t['use_concertina'] else t['user_flags'])
  if program.NeedsClingo():
    return 'needs_clingo', '', None
  sql = program.FormattedPredicateSql(t['predicate'])
  execution = program.execution
  ralib.Redirect(execution)
  if any(it.get('plan') is not None for it in execution.iterations.values()):
    return 'python_plan', '', None
  connection = duckdb.connect()
  if t['use_concertina']:
    def Runner(sql_, engine_, is_final):
      if is_final:
        cur = connection.sql(sql_)
        return cur.columns, cur.fetchall()
      connection.sql(sql_)
    header, rows = concertina_lib.ExecuteLogicaProgram([execution], Runner, 'duckdb',
                                                       display_mode='silent')[t['predicate']]
    text = sqlite3_logica.ArtisticTable(header, rows)
  else:
    df = connection.sql(sql).df()
    header, rows = list(df.columns), list(df.itertuples(index=False, name=None))
    text = sqlite3_logica.DataframeAsArtisticTable(df)
  golden_path = os.path.join(ROOT, 'integration_tests', t['golden'])
  if not os.path.isfile(golden_path):
    return 'no_golden', '', (header, rows, text)
  golden = open(golden_path, encoding='utf-8').read()
  same = text.replace('\r\n', '\n') == golden.replace('\r\n', '\n')
  iterations = [n for n, it in execution.iterations.items()
                if any(p in execution.table_to_export_map for p in it['predicates'])]
  tables = len(execution.table_to_export_map) - 1
  detail = 'loops=%d tables=%d order_by=%s' % (len(iterations), tables, bool(program.annotations.OrderBy(t['predicate'])))
  return ('golden_ok' if same else 'GOLDEN_DIFFERS'), detail, (header, rows, text)


def main():
  ap = argparse.ArgumentParser()
  ap.add_argument('--only')
  ap.add_argument('--write')
  args = ap.parse_args()
  tally = collections.Counter()
  for t in Calls():
    if args.only and not re.search(args.only, t['name']):
      continue
    try:
      status, detail, data = RunOne(t)
    except FileNotFoundError as e:
      status, detail, data = 'no_source', str(e)[-60:], None
    except BaseException as e:  # pylint: disable=broad-except
      if isinstance(e, KeyboardInterrupt):
        raise
      status, detail, data = 'fails', '%s: %s' % (type(e).__name__, ralib.Clean(e)[:110].replace('\n', ' ')), None
    tally[status] += 1
    print('%-15s %-44s %-9s %s' % (status, t['name'], 'concertina' if t['use_concertina'] else 'script', detail))
    sys.stdout.flush()
    if args.write and data and status in ('golden_ok', 'GOLDEN_DIFFERS'):
      os.makedirs(args.write, exist_ok=True)
      with open(os.path.join(args.write, t['name'].replace('/', '__') + '.json'), 'w', encoding='utf-8',
                newline='\n') as f:
        json.dump({'test': t, 'status': status, 'header': list(data[0]),
                   'rows': [[repr(v) for v in r] for r in data[1]]}, f, indent=1, default=str)
  print('TOTAL: ' + ', '.join('%d %s' % (n, k) for k, n in sorted(tally.items())))


if __name__ == '__main__':
  main()
