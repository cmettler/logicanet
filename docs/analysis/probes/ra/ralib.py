# Shared helpers for the rung-6 probes: load a program as the reference does, record what the predicate level
# decides (placement of every table reference, unions, order/limit, materialisations), build the Concertina plan,
# and run it with a log of every action execution and every stop check.
#
# Nothing is written into D:\repos. Stop files are redirected next to this file (out/tmp).
import collections
import copy
import os
import re
import sys
import types

sys.dont_write_bytecode = True
sys.modules.setdefault('readline', types.ModuleType('readline'))
REPO = os.environ.get('LOGICA_ROOT', r'D:\repos\logica')
if REPO not in sys.path:
  sys.path.insert(0, REPO)
HERE = os.path.dirname(os.path.abspath(__file__))
TMP = os.path.join(HERE, 'out', 'tmp').replace('\\', '/')
os.makedirs(TMP, exist_ok=True)

from parser_py import parse  # noqa: E402
from compiler import universe  # noqa: E402
from compiler import functors  # noqa: E402
from compiler import rule_translate  # noqa: E402
from common import concertina_lib  # noqa: E402

ANSI = re.compile(r'\x1b\[[0-9;]*m')


def Clean(text):
  return ANSI.sub('', str(text))


def ForceDuckDb(rules):
  for r in rules:
    if r['head']['predicate_name'] == '@Engine':
      e = r['head']['record']['field_value'][0]['value']['expression']
      if 'literal' in e and 'the_string' in e['literal']:
        e['literal']['the_string']['the_string'] = 'duckdb'
  return rules


def Load(path=None, text=None, user_flags=None, force_duckdb=False):
  if text is None:
    with open(path, encoding='utf-8') as f:
      text = f.read()
  rules = parse.ParseFile(text)['rule']
  if force_duckdb:
    ForceDuckDb(rules)
  return universe.LogicaProgram(rules, user_flags=user_flags)


class Recorder(object):
  """Records the predicate-level decisions of one FormattedPredicateSql call."""

  def __init__(self):
    self.events = []            # ('table', parent, table, kind, name) | ('predicate', name, rules, kept, order, limit)
    self.placement = collections.OrderedDict()   # table -> kind (first seen)
    self.reads = collections.OrderedDict()       # statement owner -> ordered list of (table, kind)
    self.unions = collections.OrderedDict()      # predicate -> {'rules', 'nil', 'order_by', 'limit', 'distinct'}
    self.compiles = collections.Counter()        # predicate -> times PredicateSql ran for it
    self.active = False


def Install(recorder):
  """Wraps SubqueryTranslator.TranslateTable and LogicaProgram.PredicateSql / SingleRuleSql. Returns an undo."""
  saved_tt = universe.SubqueryTranslator.TranslateTable
  saved_ps = universe.LogicaProgram.PredicateSql
  saved_srs = universe.LogicaProgram.SingleRuleSql
  stack = []   # predicates being compiled by PredicateSql, innermost last

  def Kind(self, table):
    program = self.program
    if table in program.table_aliases:
      return 'alias'
    if program.annotations.Ground(table):
      return 'ground' if table in program.defined_predicates else 'ground_external'
    if table in program.defined_predicates:
      return 'with' if program.execution.With(table) else 'inline'
    return 'external'

  def TranslateTable(self, table, external_vocabulary, edge_needed=True):
    if recorder.active:
      kind = Kind(self, table)
      statement = self.execution.workflow_predicates_stack[-1]
      reader = stack[-1] if stack else None
      recorder.events.append(('table', statement, reader, table, kind, bool(external_vocabulary), edge_needed))
      recorder.placement.setdefault(table, kind)
      recorder.reads.setdefault(statement, [])
      if (table, kind) not in recorder.reads[statement]:
        recorder.reads[statement].append((table, kind))
    return saved_tt(self, table, external_vocabulary, edge_needed)

  def PredicateSql(self, name, allocator=None, external_vocabulary=None):
    if not recorder.active:
      return saved_ps(self, name, allocator, external_vocabulary)
    rules = list(self.GetPredicateRules(name))
    recorder.compiles[name] += 1
    entry = {'rules': len(rules), 'nil': 0,
             'distinct': any('distinct_denoted' in r for r in rules),
             'order_by': self.annotations.OrderBy(name), 'limit': self.annotations.LimitOf(name)}
    stack.append(name)
    frame = {'nil': 0}
    nil_frames.append(frame)
    try:
      sql = saved_ps(self, name, allocator, external_vocabulary)
    finally:
      stack.pop()
      nil_frames.pop()
    entry['nil'] = frame['nil']
    recorder.unions[name] = entry
    return sql

  nil_frames = []

  def SingleRuleSql(self, rule, allocator=None, external_vocabulary=None, is_combine=False, must_not_be_nil=False):
    sql = saved_srs(self, rule, allocator, external_vocabulary, is_combine, must_not_be_nil)
    if recorder.active and not is_combine and nil_frames and sql.startswith('/* nil */'):
      nil_frames[-1]['nil'] += 1
    return sql

  universe.SubqueryTranslator.TranslateTable = TranslateTable
  universe.LogicaProgram.PredicateSql = PredicateSql
  universe.LogicaProgram.SingleRuleSql = SingleRuleSql

  def Undo():
    universe.SubqueryTranslator.TranslateTable = saved_tt
    universe.LogicaProgram.PredicateSql = saved_ps
    universe.LogicaProgram.SingleRuleSql = saved_srs
  return Undo


def Compile(program, predicate):
  """FormattedPredicateSql with the recorder on. Returns (recorder, execution, sql)."""
  recorder = Recorder()
  undo = Install(recorder)
  recorder.active = True
  try:
    sql = program.FormattedPredicateSql(predicate)
  finally:
    recorder.active = False
    undo()
  return recorder, program.execution, sql


def Redirect(execution):
  """Moves the stop files of an execution into out/tmp and deletes stale ones."""
  fix = lambda s: (re.sub(r"(^|')/tmp/logical_stop_", lambda m: m.group(1) + TMP + '/logical_stop_', s)
                   if isinstance(s, str) else s)
  for k in list(execution.table_to_export_map):
    execution.table_to_export_map[k] = fix(execution.table_to_export_map[k])
  for it in execution.iterations.values():
    it['stop_signal'] = fix(it.get('stop_signal'))
    if it['stop_signal'] and os.path.isfile(it['stop_signal']):
      os.remove(it['stop_signal'])


def Plan(executions, engine='duckdb'):
  config, preambles, iterations, final_predicates = concertina_lib.BuildConcertina(executions, engine)
  return config, preambles, iterations, final_predicates


def Trace(executions, connection=None, engine='duckdb', keep_sql=False, table_probe=None):
  """Runs the executions through Concertina. Returns (results, log).

  log: list of ('run', action, nth) and ('stop?', action, count, fired); with table_probe (a function of the
  connection and the action name returning anything) ('probe', action, value) after each run."""
  import duckdb
  for e in executions:
    Redirect(e)
  connection = connection or duckdb.connect()
  log = []
  runs = collections.Counter()
  current = {'action': None}

  def Runner(sql, engine_, is_final):
    if is_final:
      cur = connection.sql(sql)
      return cur.columns, cur.fetchall()
    connection.sql(sql)

  saved_run = concertina_lib.ConcertinaQueryEngine.Run
  saved_stop = concertina_lib.Concertina.ActionIterationWantsToStopBySignal

  def Run(self, action):
    if action.get('launcher') == 'query':
      p = action['predicate']
      runs[p] += 1
      current['action'] = p
      log.append(('run', p, runs[p]) + ((action['sql'],) if keep_sql else ()))
    r = saved_run(self, action)
    if table_probe and action.get('launcher') == 'query':
      log.append(('probe', action['predicate'], table_probe(connection, action['predicate'])))
    return r

  def Stop(self, action):
    fired = saved_stop(self, action)
    if self.ActionIterationStopSignal(action):
      checked = not (self.action_iterations_complete[action] % self.ActionIterationStopCadence(action))
      log.append(('stop?', action, self.action_iterations_complete[action], checked, fired))
    return fired

  concertina_lib.ConcertinaQueryEngine.Run = Run
  concertina_lib.Concertina.ActionIterationWantsToStopBySignal = Stop
  try:
    results = concertina_lib.ExecuteLogicaProgram(executions, Runner, engine, display_mode='silent')
  finally:
    concertina_lib.ConcertinaQueryEngine.Run = saved_run
    concertina_lib.Concertina.ActionIterationWantsToStopBySignal = saved_stop
  return results, log, runs, connection


def RunCounts(log):
  counts = collections.OrderedDict()
  for entry in log:
    if entry[0] == 'run':
      counts[entry[1]] = entry[2]
  return counts


def Compress(log):
  """The run order with consecutive repeats of the same sweep collapsed: 'A B C x9, A'."""
  order = [e[1] for e in log if e[0] == 'run']
  out = []
  i = 0
  while i < len(order):
    best = (1, 1)
    for width in range(1, min(12, (len(order) - i) // 2) + 1):
      reps = 1
      while order[i + reps * width:i + (reps + 1) * width] == order[i:i + width]:
        reps += 1
      if reps > 1 and reps * width > best[0] * best[1]:
        best = (width, reps)
    width, reps = best
    if reps > 1:
      out.append('[' + ' '.join(order[i:i + width]) + '] x%d' % reps)
    else:
      out.append(order[i])
    i += width * reps
  return ', '.join(out)
