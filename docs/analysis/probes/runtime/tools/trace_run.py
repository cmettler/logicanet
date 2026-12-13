"""Instrumented runner: logs every SQL statement Logica sends to DuckDB.

Usage: python -B trace_run.py <file.l> <Predicate> [--print-sql-max N]
Does not write inside the repo: stop-signal files are redirected to scratchpad.
"""
import os
import re
import sys

REPO = r'D:\repos\logica'
SCRATCH = os.path.dirname(os.path.abspath(__file__)).replace('\\', '/')
sys.path.insert(0, REPO)
sys.dont_write_bytecode = True

from compiler.dialect_libraries import recursion_library
from common import concertina_lib
from tools import run_in_terminal
from compiler import universe
from parser_py import parse

# Redirect /tmp stop files to scratchpad.
for fn in ('GetDiamondRecursionFunctor', 'GetFlatIterativeRecursionFunctor'):
  orig = getattr(recursion_library, fn)
  def make(orig):
    def patched(*a, **k):
      return orig(*a, **k).replace('/tmp/logical_stop_',
                                   SCRATCH + '/logical_stop_')
    return patched
  setattr(recursion_library, fn, make(orig))

LOG = []
MAXLEN = 100000


class TracingRunner(run_in_terminal.SqlRunner):
  def __call__(self, sql, engine, is_final):
    LOG.append((sql, is_final))
    return super().__call__(sql, engine, is_final)


def main():
  filename, predicate = sys.argv[1], sys.argv[2]
  maxlen = int(sys.argv[3]) if len(sys.argv) > 3 else 600
  rules = parse.ParseFile(open(filename).read())['rule']
  program = universe.LogicaProgram(rules)
  engine = program.annotations.Engine()
  formatted = program.FormattedPredicateSql(predicate)
  ex = program.execution
  print('=== iterations:')
  for k, v in ex.iterations.items():
    print('  ', k, {a: b for a, b in v.items()})
  print('=== table_to_export_map keys:', list(ex.table_to_export_map))
  print('=== dependency_edges:', sorted(set(ex.dependency_edges)))
  print('=== data_dependency_edges:', sorted(set(ex.data_dependency_edges)))

  # Wrap os.path.isfile / open on the stop signal to log reads.
  orig_wants = concertina_lib.Concertina.ActionIterationWantsToStopBySignal
  def wants(self, action):
    r = orig_wants(self, action)
    sig = self.ActionIterationStopSignal(action)
    if sig:
      content = None
      if os.path.isfile(sig):
        content = open(sig).read()
      LOG.append(('-- [HOST] after %s (iteration #%d): read stop file %s -> %r => stop=%s' % (
          action, self.action_iterations_complete[action],
          os.path.basename(sig), content, r), None))
    return r
  concertina_lib.Concertina.ActionIterationWantsToStopBySignal = wants

  result = concertina_lib.ExecuteLogicaProgram(
      [ex], TracingRunner(engine, logic_program=program), engine,
      display_mode='silent')
  print('=== %d runner calls (each call may hold several ;-separated statements):' % sum(1 for s, f in LOG if f is not None))
  seen = {}
  n = 0
  for (sql, is_final) in LOG:
    if is_final is None:
      print(sql)
      continue
    n += 1
    s = sql.strip()
    if s in seen:
      head = ' | '.join(l.strip() for l in s.split('\n') if re.match(r'\s*(CREATE|COPY|DROP|SELECT \* FROM|INSERT)', l) or 'COPY ' in l)[:230]
      print('--- call #%d final=%s len=%d  == same text as call #%d  [%s]' % (n, is_final, len(sql), seen[s], head))
      continue
    seen[s] = n
    if len(s) > maxlen:
      s = s[:maxlen] + ' ...[%d chars]' % len(sql)
    print('--- call #%d final=%s len=%d\n%s' % (n, is_final, len(sql), s))
  print('=== RESULT')
  header, rows = result[predicate]
  print(header)
  for r in rows[:2000]:
    print(r)


main()
