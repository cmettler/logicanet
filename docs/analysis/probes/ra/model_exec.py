# model_exec.py: the loop semantics claimed in report 10 §4, as an executor that does not use Concertina, compared
# with Concertina on real programs.
#
#   python -X utf8 -B model_exec.py --corpus [--only REGEX]      every corpus program with a Test predicate
#   python -X utf8 -B model_exec.py progs/x.l Test [more files...]
#
# The model executor takes the reference's compiled plan (nodes with SQL, requires, iterations) and runs it by the
# rules of the report:
#   * units in dependency order (a loop is one unit, requiring what its members require from outside);
#   * a loop keeps its members in a FIFO in @Iteration order; after a member ran for the n-th time it leaves the
#     loop if n >= repetitions, or if (n % cadence == 0) and (the stop is latched, or the stop relation as its
#     last writer left it is not empty: then the stop is latched); else it goes to the back of the FIFO;
#   * the stop relation is read from the table (no file): the COPY ... TO '<stop file>' is cut out of the SQL.
# It then compares the rows of the goal and how often each node ran with what Concertina did.
import argparse
import collections
import copy
import json
import os
import re
import sys
import time

import ralib
from parser_py import parse
from compiler import universe
from compiler import dialects
from common import concertina_lib

COPY = re.compile(r"COPY (\S+) TO '([^']*)';\n?")


def ModelRun(config, preambles, iterations, finals, connection):
  for preamble in sorted(preambles):
    if preamble:
      connection.sql(preamble)
  nodes = {n['name']: n for n in config}
  loop_of = {}
  for name, it in iterations.items():
    for p in it['predicates']:
      if p in nodes:
        loop_of[p] = name
  units = collections.OrderedDict()   # unit name -> members
  for name in sorted(nodes):
    if name in loop_of:
      members = [p for p in iterations[loop_of[name]]['predicates'] if p in nodes]
      units.setdefault('loop:' + loop_of[name], members)
    else:
      units[name] = [name]
  unit_of = {m: u for u, ms in units.items() for m in ms}
  requires = {u: {unit_of[r] for m in ms for r in nodes[m]['requires'] if r in unit_of} - {u}
              for u, ms in units.items()}
  runs = collections.Counter()
  order = []
  results = {}

  def Execute(name):
    action = nodes[name]['action']
    if action.get('launcher') != 'query':
      return None
    runs[name] += 1
    order.append(name)
    sql = action['sql']
    stop_table = None
    m = COPY.search(sql)
    if m and name in loop_of and m.group(2) == iterations[loop_of[name]].get('stop_signal'):
      stop_table = m.group(1)
      sql = COPY.sub('', sql)
    if nodes[name]['type'] == 'final':
      cur = connection.sql(sql)
      results[name] = (cur.columns, cur.fetchall())
    else:
      connection.sql(sql)
    if stop_table:
      return connection.sql('SELECT count(*) > 0 FROM %s' % stop_table).fetchall()[0][0]
    return None

  done = set()
  while len(done) < len(units):
    ready = sorted(u for u in units if u not in done and requires[u] <= done)
    assert ready, 'cycle'
    u = ready[0]
    if not u.startswith('loop:'):
      Execute(u)
    else:
      it = iterations[u[len('loop:'):]]
      repetitions = it['repetitions']
      cadence = it.get('stop_cadence') or 1
      has_stop = bool(it.get('stop_signal'))
      latched = False
      stop_not_empty = False        # the stop relation as its last writer left it; False before any wrote it
      fifo = collections.deque(units[u])
      count = collections.Counter()
      while fifo:
        m = fifo.popleft()
        wrote = Execute(m)
        if wrote is not None:
          stop_not_empty = wrote
        count[m] += 1
        if count[m] >= repetitions:
          continue
        if has_stop and count[m] % cadence == 0 and (latched or stop_not_empty):
          latched = True
          continue
        fifo.append(m)
    done.add(u)
  return results, runs, order


def Canon(rows):
  return sorted(repr(r) for r in rows)


def Compare(program, predicate, verbose=False):
  """Returns (status, detail)."""
  import duckdb
  try:
    recorder, execution, sql = ralib.Compile(program, predicate)
  except Exception as e:  # pylint: disable=broad-except
    return 'compile_error', ralib.Clean(e)[:120].replace('\n', ' ')
  ralib.Redirect(execution)
  config, preambles, iterations, finals = ralib.Plan([execution])
  if any(it.get('plan') is not None for it in iterations.values()):
    return 'python_plan', 'neural or socratic iteration'
  try:
    reference, log, ref_runs, _ = ralib.Trace([execution], connection=duckdb.connect())
  except Exception as e:  # pylint: disable=broad-except
    return 'reference_fails', '%s: %s' % (type(e).__name__, str(e)[:100].replace('\n', ' '))
  try:
    model, runs, order = ModelRun(config, preambles, iterations, finals, duckdb.connect())
  except Exception as e:  # pylint: disable=broad-except
    return 'MODEL_FAILS', '%s: %s' % (type(e).__name__, str(e)[:200].replace('\n', ' '))
  loops = sum(1 for it in iterations.values() if any(p in ref_runs for p in it['predicates']))
  detail = '%d nodes, %d loops, %d executions' % (len(config), loops, sum(ref_runs.values()))
  if dict(ref_runs) != dict(runs):
    diff = {k: (ref_runs.get(k), runs.get(k)) for k in set(ref_runs) | set(runs) if ref_runs.get(k) != runs.get(k)}
    return 'RUNS_DIFFER', '%s %s' % (detail, diff)
  ref_header, ref_rows = reference[predicate]
  header, rows = model[predicate]
  if list(ref_header) != list(header):
    return 'HEADER_DIFFERS', detail
  ordered = bool(program.annotations.OrderBy(predicate))
  same = (ref_rows == rows) if ordered else (Canon(ref_rows) == Canon(rows))
  if not same:
    def Loose(v):
      if isinstance(v, (list, tuple)):
        return sorted((Loose(x) for x in v), key=repr)
      if isinstance(v, dict):
        return sorted(((k, Loose(x)) for k, x in v.items()), key=repr)
      return v
    if Canon(Loose(r) for r in ref_rows) == Canon(Loose(r) for r in rows):
      return 'same_but_list_order', detail
    return 'ROWS_DIFFER', '%s; %d vs %d rows' % (detail, len(ref_rows), len(rows))
  kind = 'same_loops' if loops else 'same'
  return kind, detail


def main():
  ap = argparse.ArgumentParser()
  ap.add_argument('files', nargs='*')
  ap.add_argument('--corpus', action='store_true')
  ap.add_argument('--corpora', default=r'D:\repos\logicanet\artifacts\reference')
  ap.add_argument('--only')
  ap.add_argument('--goal', default='Test')
  args = ap.parse_args()
  library_text = dialects.Get('duckdb').LibraryProgram()
  original_parse = parse.ParseFile
  cache = {}

  def ParseFile(s, *a, **k):
    if s is library_text and not a and not k:
      if 'lib' not in cache:
        cache['lib'] = original_parse(s)
      return copy.deepcopy(cache['lib'])
    return original_parse(s, *a, **k)
  parse.ParseFile = ParseFile

  jobs = []
  if args.corpus:
    for corpus in ['parse', 'quirks']:
      with open(os.path.join(args.corpora, corpus, 'manifest.json'), encoding='utf-8') as f:
        manifest = json.load(f)
      sources = manifest.get('sources', manifest['reference'])
      for file in manifest['files']:
        if file['outcome'] == 'rules' and (not args.only or re.search(args.only, file['path'])):
          jobs.append((corpus + '/' + file['path'], os.path.join(sources, file['path']), manifest['reference']))
  i = 0
  while i < len(args.files):
    jobs.append((args.files[i], args.files[i], None))
    i += 1
  tally = collections.Counter()
  started = time.time()
  for label, path, root in jobs:
    with open(path, encoding='utf-8') as f:
      text = f.read()
    try:
      parse.TOO_MUCH = 'too much'
      rules = original_parse(text, import_root=root) if root else original_parse(text)
      rules = ralib.ForceDuckDb(rules['rule'])
      if not any(r['head']['predicate_name'] == args.goal for r in rules) and not any(
          r['head']['predicate_name'] == '@Make' and args.goal in str(r['head']['record']['field_value'][0])
          for r in rules):
        tally['no_goal'] += 1
        continue
      program = universe.LogicaProgram(rules)
    except BaseException as e:  # pylint: disable=broad-except
      if isinstance(e, KeyboardInterrupt):
        raise
      tally['build_error'] += 1
      print('%-14s %s %s' % ('build_error', label, type(e).__name__))
      continue
    status, detail = Compare(program, args.goal)
    tally[status] += 1
    print('%-14s %s  %s' % (status, label, detail))
    sys.stdout.flush()
  print('TOTAL %d programs in %.0f s: %s' % (len(jobs), time.time() - started,
                                             ', '.join('%d %s' % (n, k) for k, n in sorted(tally.items()))))


if __name__ == '__main__':
  main()
