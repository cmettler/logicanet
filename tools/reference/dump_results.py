"""Prototype results oracle for rung 7 (report 11 §5): what the reference returns when it runs a goal on DuckDB.

Cases
  corpus   every program of both corpora (the manifests of tools/reference/dump_parse.py: the 310 .l files of the
           reference checkout and the quirk corpus) that parses and has the goal(s) asked for with --goals
           (default: Test), with every @Engine rewritten to "duckdb" (as dump_types.py, dump_cq.py, dump_ra.py do);
  golden   every RunTest call of integration_tests/run_tests.py whose program is a DuckDB program as written (an
           @Engine("duckdb"), none at all, or "psql" rewritten by duckify_psql), with its predicate, flags and
           import root, and the golden text.

Each goal is compiled with the reference's own FormattedPredicateSql and run with its own Concertina
(concertina_lib.ExecuteLogicaProgram), one fresh in-memory connection per run, twice. The stop files
('/tmp/logical_stop_*') are redirected to <out>/tmp and deleted before every run (report 03 §1.5).

Output: <out>/<corpus>/<path>.json per program, <out>/golden/<name>.json per golden test, <out>/manifest.json,
<out>/summary.txt. Per goal:

  "goal", "outcome"   ok | compile_error | type_error | functor_error | run_error | python_plan | needs_clingo |
                      timeout | crash          ("message" for the errors, colours removed)
  "header"            the column names of the result, in order
  "types"             the DuckDB type of every column, as the Python client prints it (BIGINT, DOUBLE[], STRUCT(...))
  "rows"              the rows of the first run, values as JSON (resultlib.Encode; report 11 §5.3)
  "text"              sqlite3_logica.ArtisticTable(header, rows): what a golden file holds
  "order_by","limit"  the goal's @OrderBy arguments and @Limit; "ordered": it has an @OrderBy
  "second"            the second run against the first: same | float | order | order! | lists | differs
                      (order: same bag, other order, goal not ordered; order!: same bag, other order, goal ordered;
                      lists: same bag once the elements of every list are sorted)
  "rows2"             the second run's rows when "second" is not "same"
  "statements","tables","loops","runs"   size of the plan and node executions of the first run
  "volatile"          the SQL calls RANDOM, nextval or GET_CURRENT_TIMESTAMP
  "model"             (--model) the plan run by resultlib.ModelRun on the Python client against Concertina's rows
  "cli"               (--cli) the same plan run by ModelRun on a DuckDB CLI process (2.0.1): version, comparison,
                      or the error
  "inline"            (--inline) the plan with record types written inline, on the CLI
  "plan"              (--plans) the reference's plan: preambles, nodes (name, type, requires, sql), iterations; a
                      stop file's name is written "stop"
  golden only: "test" (the RunTest arguments), "golden": as_test (the text produced the way the test does equals the
               golden file), "artistic" (ArtisticTable of the fetched rows equals the golden file)

Run from the repository root with Python 3.12 (duckdb 1.5.2), after tools/reference/dump_parse.py (report 11 §5;
docs/sql.md):

    python -X utf8 -B tools/reference/dump_results.py [--only RE] [--cli]
    python -X utf8 -B tools/reference/dump_results.py --goals own --out artifacts/reference/results-own

Nothing is written outside --out; the working directory of every run is <out>/cwd.
"""

import argparse
import ast
import collections
import copy
import json
import os
import re
import sys
import threading
import time
import traceback

import resultlib as rl
from resultlib import parse, universe, concertina_lib, sqlite3_logica, rule_translate, functors, infer


def Calls(root):
  tree = ast.parse(open(os.path.join(root, 'integration_tests', 'run_tests.py'), encoding='utf-8').read())
  result = []
  for node in ast.walk(tree):
    if isinstance(node, ast.Call) and getattr(node.func, 'id', None) == 'RunTest':
      try:
        args = [ast.literal_eval(a) for a in node.args]
        kwargs = {k.arg: ast.literal_eval(k.value) for k in node.keywords}
      except ValueError:
        continue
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


class Budget(object):
  """A wall-clock limit for one run: the runner checks it between statements, a timer interrupts a long statement."""

  def __init__(self, seconds, connection):
    self.deadline = time.time() + seconds
    self.timer = threading.Timer(seconds, self.Fire)
    self.timer.daemon = True
    self.connection = connection
    self.fired = False
    self.timer.start()

  def Fire(self):
    self.fired = True
    try:
      self.connection.interrupt()
    except Exception:  # pylint: disable=broad-except
      pass

  def Check(self):
    if self.fired or time.time() > self.deadline:
      self.fired = True
      raise TimeoutError('run exceeded its time budget')

  def Done(self):
    self.timer.cancel()


def RunReference(execution, goal, timeout):
  """One run through the reference's Concertina on a fresh connection. Returns (header, types, rows, raw_rows, runs)."""
  connection = rl.PythonConnection()
  budget = Budget(timeout, connection)
  runs = collections.Counter()
  captured = {}

  def Runner(sql, engine, is_final):
    budget.Check()
    runs['n'] += 1
    if is_final:
      cur = connection.connection.sql(sql)
      columns, types_ = list(cur.columns), [str(t) for t in cur.types]
      rows = cur.fetchall()
      captured[sql] = (columns, types_, rows)
      return columns, rows
    connection.connection.sql(sql)
  try:
    results = concertina_lib.ExecuteLogicaProgram([execution], Runner, 'duckdb', display_mode='silent')
    header, raw = results[goal]
    types_ = None
    for columns, t, rows in captured.values():
      if rows is raw or (columns == list(header) and rows == raw):
        types_ = t
    return list(header), types_, [[rl.Encode(v) for v in r] for r in raw], raw, runs['n']
  except Exception:
    if budget.fired:
      raise TimeoutError('run exceeded its time budget')
    raise
  finally:
    budget.Done()
    connection.close()


def Compile(rules, goal, user_flags, tmp):
  program = universe.LogicaProgram(copy.deepcopy(rules), user_flags=user_flags)
  if program.NeedsClingo():
    return program, None, 'needs_clingo'
  sql = program.FormattedPredicateSql(goal)
  execution = program.execution
  rl.Redirect(execution, tmp)
  if any(it.get('plan') is not None for it in execution.iterations.values()):
    return program, execution, 'python_plan'
  return program, execution, 'ok'


def RunGoal(rules, goal, args, user_flags=None):
  """Compiles and runs one goal twice. Returns the goal's record."""
  record = {'goal': goal}
  tmp = os.path.join(args.out, 'tmp')
  runs = []
  plan = None
  try:
    for i in range(args.runs):
      program, execution, status = Compile(rules, goal, user_flags, tmp)
      if status != 'ok':
        record['outcome'] = status
        return record
      if i == 0:
        plan = rl.PlanOf(execution, goal)
        export = execution.table_to_export_map
        iterations = [n for n, it in execution.iterations.items() if any(p in export for p in it['predicates'])]
        record['order_by'] = program.annotations.OrderBy(goal) or []
        record['limit'] = program.annotations.LimitOf(goal)
        record['ordered'] = bool(record['order_by'])
        record['statements'] = len(export)
        record['tables'] = len(export) - 1
        record['loops'] = len(iterations)
        record['volatile'] = any(rl.VOLATILE.search(s or '') for s in export.values())
      runs.append(RunReference(execution, goal, args.timeout))
  except rule_translate.RuleCompileException as e:
    record['outcome'] = 'compile_error'
    record['message'] = rl.Clean(e)[:600]
    return record
  except infer.TypeErrorCaughtException as e:
    record['outcome'] = 'type_error'
    record['message'] = rl.Clean(e)[:600]
    return record
  except functors.FunctorError as e:
    record['outcome'] = 'functor_error'
    record['message'] = rl.Clean(e)[:600]
    return record
  except TimeoutError as e:
    record['outcome'] = 'timeout'
    record['message'] = str(e)
    return record
  except Exception as e:  # pylint: disable=broad-except
    module = type(e).__module__ or ''
    if module.startswith('duckdb') or module.startswith('_duckdb'):
      record['outcome'] = 'run_error'
    else:
      record['outcome'] = 'crash'
    record['message'] = '%s: %s' % (type(e).__name__, rl.Clean(e)[:600])
    return record
  header, types_, rows, raw, n = runs[0]
  record.update(outcome='ok', header=header, types=types_, rows=rows, runs=n,
                text=sqlite3_logica.ArtisticTable(header, raw))
  if len(runs) > 1:
    record['second'] = rl.CompareRows(rows, runs[1][2], types_, record['ordered'])
    if runs[1][0] != header or runs[1][1] != types_:
      record['second'] = 'differs'
    if record['second'] != 'same':
      record['rows2'] = runs[1][2]
  record['_plan'] = plan
  record['_raw'] = raw
  return record


def CrossCheck(record, args):
  """Runs the plan of an ok goal with ModelRun on the Python client and on the CLI and compares with Concertina."""
  plan = record.get('_plan')
  if record.get('outcome') != 'ok' or plan is None:
    return
  cwd = os.path.join(args.out, 'cwd')
  inline_plan = None
  if args.inline:
    try:
      inline_plan, _ = rl.InlineTypes(plan)
    except Exception as e:  # pylint: disable=broad-except
      record['inline'] = {'error': '%s: %s' % (type(e).__name__, e)}
  for key, make, the_plan in (
      ('model', rl.PythonConnection if args.model else None, plan),
      ('cli', (lambda: rl.CliConnection(args.cli_path, cwd=cwd)) if args.cli else None, plan),
      ('inline', (lambda: rl.CliConnection(args.cli_path, cwd=cwd)) if inline_plan else None, inline_plan)):
    if make is None:
      continue
    info = {}
    connection = None
    try:
      connection = make()
      info['version'] = connection.version
      budget = Budget(args.timeout, connection)
      try:
        results, runs = rl.ModelRun(the_plan, connection, deadline=budget.deadline)
      finally:
        budget.Done()
      header, types_, rows = results[record['goal']]
      info['runs'] = sum(runs.values())
      info['header'] = 'same' if header == record['header'] else header
      info['types'] = 'same' if types_ == record['types'] else types_
      info['rows'] = rl.CompareRows(record['rows'], rows, record['types'] if key == 'model' else types_,
                                    record['ordered'])
      if info['rows'] not in ('same', 'float') and info['types'] != 'same':
        # other column types (an integer column that became a HUGEINT, ...): compare with the reference's types
        try:
          info['rows_by_reference_types'] = rl.CompareRows(record['rows'], rows, record['types'], record['ordered'])
        except Exception as e:  # pylint: disable=broad-except
          info['rows_by_reference_types'] = 'error: %s' % e
      if info['rows'] not in ('same', 'float'):
        info['their_rows'] = rows[:50]
    except Exception as e:  # pylint: disable=broad-except
      info['error'] = '%s: %s' % (type(e).__name__, rl.Clean(e)[:500])
    finally:
      if connection is not None:
        connection.close()
    record[key] = info


KEEP_PLAN = [False]


def Strip(record):
  out = {k: v for k, v in record.items() if not k.startswith('_')}
  if KEEP_PLAN[0] and record.get('_plan'):
    plan = json.loads(rl.STOP_FILE.sub('stop', json.dumps(record['_plan'])))
    out['plan'] = plan
  return out


def GoldenCase(t, root, args):
  src = os.path.join(root, 'integration_tests', t['src'])
  text = open(src, encoding='utf-8').read()
  if t['duckify_psql']:
    text = text.replace('"psql"', '"duckdb"')
  import_root = t['import_root']
  if import_root is None:
    import_root = root
  elif isinstance(import_root, str):
    import_root = os.path.join(root, import_root)
  else:
    import_root = [os.path.join(root, r) for r in import_root]
  rules = parse.ParseFile(text, import_root=import_root)['rule']
  engine = rl.EngineOf(rules)
  if engine != 'duckdb':
    return {'test': t, 'goal': t['predicate'], 'outcome': 'other_engine', 'message': engine}
  flags = None if t['use_concertina'] else t['user_flags']   # logica_test.py:166-172
  record = RunGoal(rules, t['predicate'], args, user_flags=flags)
  record['test'] = t
  golden_path = os.path.join(root, 'integration_tests', t['golden'])
  if record.get('outcome') == 'ok' and os.path.isfile(golden_path):
    golden = open(golden_path, encoding='utf-8').read().replace('\r\n', '\n')
    info = {'file': t['golden'], 'artistic': record['text'].replace('\r\n', '\n') == golden}
    if t['use_concertina']:
      info['as_test'] = info['artistic']
    else:
      try:
        import duckdb
        program = universe.LogicaProgram(copy.deepcopy(rules), user_flags=t['user_flags'])
        sql = program.FormattedPredicateSql(t['predicate'])
        df = duckdb.connect().sql(sql).df()
        info['as_test'] = sqlite3_logica.DataframeAsArtisticTable(df).replace('\r\n', '\n') == golden
      except Exception as e:  # pylint: disable=broad-except
        info['as_test'] = False
        info['as_test_error'] = '%s: %s' % (type(e).__name__, rl.Clean(e)[:200])
    record['golden'] = info
  return record


def main():
  ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
  ap.add_argument('--logica', default=rl.REPO)
  ap.add_argument('--corpora', default='artifacts/reference',
                  help='where dump_parse.py wrote its manifests (read only)')
  ap.add_argument('--corpus-names', default='parse,quirks',
                  help='the corpora under --corpora to run (e.g. expected: test/Logicanet.Compiler.Tests/Expected)')
  ap.add_argument('--out', default='artifacts/reference/results')
  ap.add_argument('--only', help='regex on corpus/path or golden name')
  ap.add_argument('--goals', default='Test', help='Test, a comma list of names, or own: every predicate of the text')
  ap.add_argument('--kinds', default='corpus,golden')
  ap.add_argument('--runs', type=int, default=2)
  ap.add_argument('--timeout', type=float, default=60.0)
  ap.add_argument('--model', action='store_true', help='also run each plan with ModelRun on the Python client')
  ap.add_argument('--cli', action='store_true', help='also run each plan with ModelRun on the DuckDB CLI')
  ap.add_argument('--cli-path', default=rl.CLI_201)
  ap.add_argument('--inline', action='store_true',
                  help='also run each plan on the CLI with record types written inline (no CREATE TYPE)')
  ap.add_argument('--plans', action='store_true', help="write each goal's plan (the reference's SQL) into its record")
  args = ap.parse_args()
  KEEP_PLAN[0] = args.plans
  if sys.flags.utf8_mode != 1:
    sys.exit('Run with -X utf8.')
  root = os.path.abspath(args.logica)
  args.out = os.path.abspath(args.out)
  cwd = os.path.join(args.out, 'cwd')
  os.makedirs(cwd, exist_ok=True)
  os.chdir(cwd)
  kinds = args.kinds.split(',')
  entries = []
  tally = collections.Counter()
  started = time.time()

  def Note(kind, name, record):
    second = record.get('second', '')
    extra = ' '.join('%s=%s' % (k, record[k].get('rows', 'ERROR')) for k in ('model', 'cli', 'inline') if k in record)
    line = '%-7s %-13s %-62s %-6s %s %s' % (kind, record['outcome'], name + ':' + record['goal'], second, extra,
                                             (record.get('message') or '')[:90].replace('\n', ' '))
    print(line.rstrip())
    sys.stdout.flush()
    entry = {'kind': kind, 'name': name, 'goal': record['goal'], 'outcome': record['outcome'],
             'second': record.get('second'), 'rows': len(record.get('rows', [])) if 'rows' in record else None,
             'loops': record.get('loops'), 'tables': record.get('tables'), 'ordered': record.get('ordered'),
             'volatile': record.get('volatile')}
    for k in ('model', 'cli', 'inline'):
      if k in record:
        entry[k] = record[k].get('rows', 'error')
        if record[k].get('types') not in (None, 'same'):
          entry[k + '_types'] = 'differ'
    if 'golden' in record:
      entry['golden_as_test'] = record['golden'].get('as_test')
      entry['golden_artistic'] = record['golden'].get('artistic')
    entries.append(entry)
    tally[(kind, record['outcome'])] += 1

  if 'corpus' in kinds:
    for corpus in args.corpus_names.split(','):
      with open(os.path.join(args.corpora, corpus, 'manifest.json'), encoding='utf-8') as f:
        manifest = json.load(f)
      sources = manifest.get('sources', manifest['reference'])
      for file in manifest['files']:
        rel = file['path']
        name = corpus + '/' + rel
        if file['outcome'] != 'rules' or (args.only and not re.search(args.only, name)):
          continue
        parse.TOO_MUCH = 'too much'
        with open(os.path.join(sources, rel), encoding='utf-8') as f:
          text = f.read()
        try:
          rules = parse.ParseFile(text, import_root=root)['rule']
        except Exception as e:  # pylint: disable=broad-except
          print('corpus  parse_error   %s %s' % (name, rl.Clean(e)[:80]))
          continue
        engine = rl.EngineOf(rules)
        rl.ForceDuckDb(rules)
        own = rl.OwnPredicates(rules)
        goals = own if args.goals == 'own' else [g for g in args.goals.split(',') if g in own]
        if not goals:
          continue
        records = []
        for goal in goals:
          try:
            record = RunGoal(rules, goal, args)
            CrossCheck(record, args)
          except Exception as e:  # pylint: disable=broad-except
            record = {'goal': goal, 'outcome': 'crash', 'message': traceback.format_exc()[-600:]}
          records.append(Strip(record))
          Note('corpus', name, record)
        target = os.path.join(args.out, corpus, rel + '.json')
        os.makedirs(os.path.dirname(target), exist_ok=True)
        with open(target, 'w', encoding='utf-8', newline='\n') as f:
          json.dump({'program': rel, 'corpus': corpus, 'engine_as_written': engine, 'goals': records}, f, indent=1,
                    ensure_ascii=False)

  if 'golden' in kinds:
    for t in Calls(root):
      if args.only and not re.search(args.only, 'golden/' + t['name']):
        continue
      try:
        record = GoldenCase(t, root, args)
        CrossCheck(record, args)
      except FileNotFoundError as e:
        record = {'test': t, 'goal': t['predicate'], 'outcome': 'no_source', 'message': str(e)[-80:]}
      except Exception as e:  # pylint: disable=broad-except
        record = {'test': t, 'goal': t['predicate'], 'outcome': 'crash', 'message': traceback.format_exc()[-600:]}
      Note('golden', t['name'], record)
      if record['outcome'] == 'other_engine':
        continue
      target = os.path.join(args.out, 'golden', t['name'].replace('/', '__') + '.json')
      os.makedirs(os.path.dirname(target), exist_ok=True)
      with open(target, 'w', encoding='utf-8', newline='\n') as f:
        json.dump(Strip(record), f, indent=1, ensure_ascii=False)

  import duckdb
  summary = ['%-7s %-14s %d' % (k[0], k[1], n) for k, n in sorted(tally.items())]
  for kind in kinds:
    ok = [e for e in entries if e['kind'] == kind and e['outcome'] == 'ok']
    summary.append('%s ok: %d; second run: %s' % (kind, len(ok), dict(collections.Counter(e['second'] for e in ok))))
    summary.append('%s ok: with loops %d, with tables %d, ordered %d, volatile %d' % (
        kind, sum(1 for e in ok if e['loops']), sum(1 for e in ok if e['tables']),
        sum(1 for e in ok if e['ordered']), sum(1 for e in ok if e['volatile'])))
    for k in ('model', 'cli', 'inline'):
      if any(k in e for e in ok):
        summary.append('%s ok: %s rows: %s; types differ: %d' % (
            kind, k, dict(collections.Counter(e.get(k) for e in ok)), sum(1 for e in ok if e.get(k + '_types'))))
    if kind == 'golden':
      summary.append('golden ok: as_test %d, artistic %d' % (
          sum(1 for e in ok if e.get('golden_as_test')), sum(1 for e in ok if e.get('golden_artistic'))))
  summary.append('seconds: %.0f' % (time.time() - started))
  print('\n'.join(summary))
  if not args.only:
    with open(os.path.join(args.out, 'manifest.json'), 'w', encoding='utf-8', newline='\n') as f:
      json.dump({'reference': root.replace('\\', '/'), 'duckdb': duckdb.__version__, 'goals': args.goals,
                 'entries': entries}, f, indent=1)
    with open(os.path.join(args.out, 'summary.txt'), 'w', encoding='utf-8', newline='\n') as f:
      f.write('\n'.join(summary) + '\n')


if __name__ == '__main__':
  main()
