# Shared helpers of the rung-7 probes and of dump_results.py (report 11).
#
#   * loads the reference (D:\repos\logica, read-only) with `readline` stubbed;
#   * forces a program to DuckDB, redirects and deletes the stop files of an execution;
#   * encodes result values as JSON (Encode) and brings values of two hosts to one comparable form (Canon);
#   * ModelRun: the plan executor of report 10 §4.3 / §6.5 (no Concertina, the stop relation read by a query);
#   * CliConnection: a DuckDB CLI driven as a process (stdin/stdout), used for DuckDB 2.0.1.
#
# Nothing is written into D:\repos.
import collections
import datetime
import decimal
import json
import math
import os
import re
import subprocess
import sys
import threading
import types
import uuid

sys.dont_write_bytecode = True
sys.modules.setdefault('readline', types.ModuleType('readline'))
REPO = os.environ.get('LOGICA_ROOT', r'D:\repos\logica')
if REPO not in sys.path:
  sys.path.insert(0, REPO)
HERE = os.path.dirname(os.path.abspath(__file__))
CLI_201 = os.environ.get('DUCKDB_CLI', r'D:\repos\fabricator-extension\build\release-v2\duckdb.exe')

from parser_py import parse  # noqa: E402
from compiler import universe  # noqa: E402
from compiler import dialects  # noqa: E402
from compiler import functors  # noqa: E402
from compiler import rule_translate  # noqa: E402
from common import concertina_lib  # noqa: E402
from common import sqlite3_logica  # noqa: E402
from type_inference.research import infer  # noqa: E402

ANSI = re.compile(r'\x1b\[[0-9;]*m')
STOP_FILE = re.compile(r"[^'\"]*logical_stop_[^'\"]*")
COPY = re.compile(r"COPY (\S+) TO '([^']*)';\n?")
VOLATILE = re.compile(r"RANDOM\(|nextval\(|GET_CURRENT_TIMESTAMP|\bnow\(\)|uuid\(\)", re.I)


def Clean(text):
  return ANSI.sub('', str(text))


# ---- loading -----------------------------------------------------------------------------------------------------

_library_text = dialects.Get('duckdb').LibraryProgram()
_original_parse = parse.ParseFile
_cache = {}


def _ParseFile(s, *a, **k):
  """The DuckDB library is re-parsed by every LogicaProgram (1.8 s); parse it once (as dump_ra.py does)."""
  import copy
  if s is _library_text and not a and not k:
    if 'lib' not in _cache:
      _cache['lib'] = _original_parse(s)
    return copy.deepcopy(_cache['lib'])
  return _original_parse(s, *a, **k)


parse.ParseFile = _ParseFile


def ForceDuckDb(rules):
  for r in rules:
    if r['head']['predicate_name'] == '@Engine':
      e = r['head']['record']['field_value'][0]['value']['expression']
      if 'literal' in e and 'the_string' in e['literal']:
        e['literal']['the_string']['the_string'] = 'duckdb'
  return rules


def EngineOf(rules):
  for r in rules:
    if r['head']['predicate_name'] == '@Engine':
      e = r['head']['record']['field_value'][0]['value']['expression']
      if 'literal' in e and 'the_string' in e['literal']:
        return e['literal']['the_string']['the_string']
  return 'duckdb'


def OwnPredicates(rules):
  """Head predicates of the program's text and @Make'd names, in order."""
  names = []
  for r in rules:
    name = r['head']['predicate_name']
    if name == '@Make':
      fv = r['head']['record']['field_value']
      e = fv[0]['value']['expression'] if fv else {}
      name = e.get('literal', {}).get('the_predicate', {}).get('predicate_name')
    if name and not name.startswith('@') and name not in names:
      names.append(name)
  return names


def Redirect(execution, tmp):
  """Moves the stop files of an execution into `tmp` and deletes stale ones (report 03 §1.5)."""
  os.makedirs(tmp, exist_ok=True)
  tmp = tmp.replace('\\', '/')
  fix = lambda s: (re.sub(r"(^|')/tmp/logical_stop_", lambda m: m.group(1) + tmp + '/logical_stop_', s)
                   if isinstance(s, str) else s)
  for k in list(execution.table_to_export_map):
    execution.table_to_export_map[k] = fix(execution.table_to_export_map[k])
  files = []
  for it in execution.iterations.values():
    it['stop_signal'] = fix(it.get('stop_signal'))
    if it['stop_signal']:
      files.append(it['stop_signal'])
      if os.path.isfile(it['stop_signal']):
        os.remove(it['stop_signal'])
  return files


def PlanOf(execution, goal, engine='duckdb'):
  """The Concertina plan of one execution as plain data (the saved-plan JSON of report 03 §6)."""
  config, preambles, iterations, finals = concertina_lib.BuildConcertina([execution], engine)
  nodes = []
  for n in config:
    a = n['action']
    nodes.append({'name': n['name'], 'type': n['type'], 'requires': sorted(n['requires']),
                  'launcher': a.get('launcher'), 'sql': a.get('sql')})
  its = {}
  for name, it in iterations.items():
    its[name] = {'predicates': list(it['predicates']), 'repetitions': it['repetitions'],
                 'stop_signal': it.get('stop_signal'), 'stop_cadence': it.get('stop_cadence'),
                 'mode': it.get('mode'), 'python_plan': it.get('plan') is not None}
  return {'goal': goal, 'preambles': sorted(p for p in preambles if p), 'nodes': nodes, 'iterations': its,
          'finals': list(finals)}


# ---- values ------------------------------------------------------------------------------------------------------

def Encode(v):
  """A result value as JSON (report 11 §5.3). Driven by the Python value the duckdb client returns."""
  if v is None or isinstance(v, (bool, str)):
    return v
  if isinstance(v, int):
    return v
  if isinstance(v, float):
    if math.isnan(v):
      return 'NaN'
    if math.isinf(v):
      return 'Infinity' if v > 0 else '-Infinity'
    return v
  if isinstance(v, decimal.Decimal):
    return str(v)
  if isinstance(v, (datetime.datetime, datetime.date, datetime.time, datetime.timedelta, uuid.UUID)):
    return str(v)
  if isinstance(v, (bytes, bytearray)):
    return bytes(v).hex()
  if isinstance(v, (list, tuple)):
    return [Encode(x) for x in v]
  if isinstance(v, dict):
    if set(v) == {'key', 'value'} and isinstance(v['key'], list) and isinstance(v['value'], list):
      return [[Encode(a), Encode(b)] for a, b in zip(v['key'], v['value'])]   # MAP
    return {str(k): Encode(x) for k, x in v.items()}
  return {'python': type(v).__name__, 'repr': repr(v)}


def SplitTop(s, sep=','):
  parts, depth, start, quote = [], 0, 0, False
  for i, c in enumerate(s):
    if c == '"':
      quote = not quote
    elif quote:
      continue
    elif c in '([':
      depth += 1
    elif c in ')]':
      depth -= 1
    elif c == sep and depth == 0:
      parts.append(s[start:i])
      start = i + 1
  parts.append(s[start:])
  return [p.strip() for p in parts]


def ParseType(t):
  """'STRUCT(a BIGINT, b VARCHAR[])[]' -> ('list', ('struct', [('a', ('atom','BIGINT')), ...]))."""
  t = t.strip()
  if t.endswith(']'):
    return ('list', ParseType(t[:t.rindex('[')]))
  if t.upper().startswith('STRUCT(') and t.endswith(')'):
    fields = []
    for part in SplitTop(t[7:-1]):
      if part.startswith('"'):
        end = part.index('"', 1)
        name, rest = part[1:end], part[end + 1:]
      else:
        name, _, rest = part.partition(' ')
      fields.append((name, ParseType(rest)))
    return ('struct', fields)
  if t.upper().startswith('MAP(') and t.endswith(')'):
    k, v = SplitTop(t[4:-1])
    return ('map', ParseType(k), ParseType(v))
  return ('atom', re.sub(r'\(.*\)$', '', t).upper())


INTS = {'TINYINT', 'SMALLINT', 'INTEGER', 'BIGINT', 'HUGEINT', 'UTINYINT', 'USMALLINT', 'UINTEGER', 'UBIGINT',
        'UHUGEINT'}
FLOATS = {'FLOAT', 'DOUBLE', 'REAL'}


def Canon(v, t):
  """One comparable form for a value read through the Python client (already Encode()d) or through the CLI's JSON
  output, given the parsed column type. Floats become ('f', float) so that they can be compared with a tolerance."""
  if v is None:
    return None
  kind = t[0]
  if kind == 'list':
    return [Canon(x, t[1]) for x in v]
  if kind == 'struct':
    if isinstance(v, dict):
      return [[name, Canon(v.get(name), ft)] for name, ft in t[1]]
    return ['?', v]
  if kind == 'map':
    if isinstance(v, dict):   # the CLI prints a MAP as an object
      return sorted([[json.dumps(Canon(k, t[1])), Canon(x, t[2])] for k, x in v.items()], key=json.dumps)
    return sorted([[json.dumps(Canon(k, t[1])), Canon(x, t[2])] for k, x in v], key=json.dumps)
  name = t[1]
  if name in INTS:
    return int(v)
  if name in FLOATS:
    if isinstance(v, str):
      return ['f', {'nan': 'NaN', 'inf': 'Infinity', '-inf': '-Infinity'}.get(v.lower(), v)]
    v = float(v)
    if math.isnan(v):
      return ['f', 'NaN']
    if math.isinf(v):
      return ['f', 'Infinity' if v > 0 else '-Infinity']
    return ['f', v]
  if name == 'DECIMAL':
    return ['d', str(decimal.Decimal(str(v)).normalize() + 0)]
  if name == 'BOOLEAN':
    return bool(v) if not isinstance(v, str) else v.lower() == 'true'
  if name.startswith('TIMESTAMP') or name in ('DATE', 'TIME'):
    s = str(v)
    if '.' in s:
      s = s.rstrip('0').rstrip('.')
    return s
  return v if isinstance(v, (str, int, float, bool)) else json.dumps(v, sort_keys=True)


def SameCanon(a, b, rel=1e-9):
  """Equality of two Canon() values; floats within a relative tolerance. Returns 'same', 'float' or 'differs'."""
  worst = ['same']

  def Eq(x, y):
    if isinstance(x, list) and isinstance(y, list):
      if len(x) == 2 and len(y) == 2 and x[0] == 'f' and y[0] == 'f':
        if x[1] == y[1]:
          return True
        if isinstance(x[1], float) and isinstance(y[1], float) and math.isclose(x[1], y[1], rel_tol=rel, abs_tol=1e-12):
          worst[0] = 'float'
          return True
        return False
      return len(x) == len(y) and all(Eq(p, q) for p, q in zip(x, y))
    return x == y and type(x) == type(y) or (x == y and isinstance(x, (int, float)) and isinstance(y, (int, float))
                                              and not isinstance(x, bool) and not isinstance(y, bool))
  return worst[0] if Eq(a, b) else 'differs'


def SortKey(row):
  """A total order on canonical rows for bag comparison; floats rounded so that near-equal rows sort alike."""
  def K(x):
    if isinstance(x, list):
      if len(x) == 2 and x[0] == 'f':
        return ['f', ('%.9g' % x[1]) if isinstance(x[1], float) else x[1]]
      return [K(y) for y in x]
    return x
  return json.dumps(K(row), sort_keys=True, default=str)


def CompareRows(rows_a, rows_b, types, ordered):
  """Rows of two runs. Returns 'same', 'float' (same up to float noise), 'order' (same bag, other order) or
  'differs'."""
  parsed = [ParseType(t) for t in types]
  ca = [[Canon(v, t) for v, t in zip(r, parsed)] for r in rows_a]
  cb = [[Canon(v, t) for v, t in zip(r, parsed)] for r in rows_b]
  if len(ca) != len(cb):
    return 'differs'
  direct = SameCanon(ca, cb)
  if direct != 'differs':
    return direct
  sa, sb = sorted(ca, key=SortKey), sorted(cb, key=SortKey)
  bag = SameCanon(sa, sb)
  if bag == 'differs':
    # the same rows when the elements of every list are sorted (List=, Set= without an order, StringAgg is not covered)
    la, lb = sorted(map(SortLists, ca), key=SortKey), sorted(map(SortLists, cb), key=SortKey)
    return 'lists' if SameCanon(la, lb) != 'differs' else 'differs'
  return 'order' if not ordered else 'order!'


def SortLists(x):
  """Sorts every list inside a canonical value (float pairs and struct fields keep their shape)."""
  if isinstance(x, list):
    if len(x) == 2 and x[0] in ('f', 'd') and not isinstance(x[1], list):
      return x
    inner = [SortLists(y) for y in x]
    if inner and all(isinstance(y, list) and len(y) == 2 and isinstance(y[0], str) and y[0] not in ('f', 'd')
                     for y in inner):
      return inner   # a struct: [[name, value], ...]
    return sorted(inner, key=SortKey)
  return x


TYPE_DDL = re.compile(r'create type (\w+) as struct\((.*)\);')


def InlineTypes(plan):
  """The plan with every named record type (logicarecord<n>) replaced by its STRUCT(...) text and the type DDL
  removed from the preamble: what a statement needs to be self-contained (report 11 §2.6)."""
  import copy
  defs = {}
  for preamble in plan['preambles']:
    for name, args in TYPE_DDL.findall(preamble):
      defs[name] = args
  name_re = re.compile(r'\blogicarecord\d+\b')

  def Expand(text, depth=0):
    if depth > 20:
      raise ValueError('recursive record type')
    return name_re.sub(lambda m: 'STRUCT(%s)' % Expand(defs[m.group(0)], depth + 1) if m.group(0) in defs
                       else m.group(0), text)
  out = copy.deepcopy(plan)
  out['preambles'] = ['\n'.join(l for l in p.split('\n') if 'create type' not in l and not l.startswith('-- Logica type'))
                      for p in plan['preambles']]
  for n in out['nodes']:
    if n['sql']:
      n['sql'] = Expand(n['sql'])
  return out, len(defs)


# ---- hosts -------------------------------------------------------------------------------------------------------

class PythonConnection(object):
  """The Python duckdb client (1.5.2 here), a fresh in-memory database."""

  def __init__(self):
    import duckdb
    self.version = duckdb.__version__
    self.connection = duckdb.connect(config={'allow_unsigned_extensions': 'true'})

  def execute(self, sql):
    self.connection.sql(sql)

  def query(self, sql):
    cur = self.connection.sql(sql)
    return list(cur.columns), [str(t) for t in cur.types], [[Encode(v) for v in row] for row in cur.fetchall()]

  def interrupt(self):
    self.connection.interrupt()

  def close(self):
    self.connection.close()


class CliError(Exception):
  pass


class CliConnection(object):
  """A DuckDB CLI as a process: statements go to stdin, each followed by `.print <marker>`; rows come back as JSON
  lines. One process is one in-memory database (one connection)."""

  MARK = '\x02logicanet-mark\x03'

  def __init__(self, exe=CLI_201, cwd=None):
    self.process = subprocess.Popen(
        [exe, '-no-agent', '-batch', '-jsonlines', '-unsigned'], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT, cwd=cwd, encoding='utf-8', errors='replace', bufsize=1)
    self.version = None
    self.version = self.query('select version() as v')[2][0][0]

  def _send(self, text):
    if not text.rstrip().endswith(';'):
      text = text.rstrip() + ';'
    self.process.stdin.write(text + '\n.print ' + self.MARK + '\n')
    self.process.stdin.flush()
    lines = []
    while True:
      line = self.process.stdout.readline()
      if line == '':
        raise CliError('CLI ended: ' + '\n'.join(lines)[-400:])
      line = line.rstrip('\n')
      if line == self.MARK:
        return lines
      lines.append(line)

  @staticmethod
  def _rows(lines):
    rows, errors = [], []
    for line in lines:
      if not line.strip():
        continue
      if line.startswith('{'):
        try:
          rows.append(json.loads(line, object_pairs_hook=collections.OrderedDict))
          continue
        except ValueError:
          pass
      errors.append(line)
    if errors:
      raise CliError('\n'.join(errors))
    return rows

  def execute(self, sql):
    self._rows(self._send(sql))

  def query(self, sql):
    described = self._rows(self._send('DESCRIBE ' + sql.rstrip().rstrip(';')))
    columns = [d['column_name'] for d in described]
    types_ = [d['column_type'] for d in described]
    rows = self._rows(self._send(sql))
    return columns, types_, [[r.get(c) for c in columns] for r in rows]

  def interrupt(self):
    self.process.kill()

  def close(self):
    try:
      self.process.stdin.write('.quit\n')
      self.process.stdin.flush()
      self.process.wait(timeout=10)
    except Exception:  # pylint: disable=broad-except
      self.process.kill()


# ---- the plan executor of report 10 §4.3 ------------------------------------------------------------------------

def ModelRun(plan, connection, deadline=None, cap=None):
  """Runs a plan (PlanOf) without Concertina: units in dependency order, a loop as a FIFO of its members; after its
  n-th run a member leaves if n >= repetitions, or if n is a multiple of the cadence and the stop is latched or the
  stop relation, as its last writer left it, has a row (which latches it). The stop relation is read from the table:
  the COPY ... TO '<stop file>' is cut out of the statement. Returns (results, runs)."""
  import time
  for preamble in plan['preambles']:
    connection.execute(preamble)
  nodes = {n['name']: n for n in plan['nodes']}
  iterations = plan['iterations']
  loop_of = {}
  for name, it in iterations.items():
    for p in it['predicates']:
      if p in nodes:
        loop_of[p] = name
  units = collections.OrderedDict()
  for name in sorted(nodes):
    if name in loop_of:
      units.setdefault('loop:' + loop_of[name], [p for p in iterations[loop_of[name]]['predicates'] if p in nodes])
    else:
      units[name] = [name]
  unit_of = {m: u for u, ms in units.items() for m in ms}
  requires = {u: {unit_of[r] for m in ms for r in nodes[m]['requires'] if r in unit_of} - {u}
              for u, ms in units.items()}
  runs = collections.Counter()
  results = {}

  def Execute(name):
    if deadline and time.time() > deadline:
      raise TimeoutError('deadline')
    node = nodes[name]
    if node['launcher'] != 'query':
      return None
    runs[name] += 1
    sql = node['sql']
    stop_table = None
    m = COPY.search(sql)
    if m and name in loop_of and m.group(2) == iterations[loop_of[name]].get('stop_signal'):
      stop_table = m.group(1)
      sql = COPY.sub('', sql)
    if node['type'] == 'final':
      results[name] = connection.query(sql)
    else:
      connection.execute(sql)
    if stop_table:
      return connection.query('SELECT count(*) > 0 AS c FROM %s' % stop_table)[2][0][0] in (True, 'true')
    return None

  done = set()
  while len(done) < len(units):
    ready = sorted(u for u in units if u not in done and requires[u] <= done)
    if not ready:
      raise AssertionError('Could not schedule: %s' % sorted(set(units) - done))
    unit = ready[0]
    members = units[unit]
    if not unit.startswith('loop:'):
      Execute(members[0])
    else:
      it = iterations[unit[5:]]
      repetitions = it['repetitions'] if cap is None else min(it['repetitions'], cap)
      cadence = it.get('stop_cadence') or 1
      fifo = collections.deque(members)
      count = collections.Counter()
      latched = False
      stop_has_rows = False
      while fifo:
        m = fifo.popleft()
        wrote = Execute(m)
        count[m] += 1
        if wrote is not None:
          stop_has_rows = wrote
        if count[m] >= repetitions:
          continue
        if it.get('stop_signal') and count[m] % cadence == 0 and (latched or stop_has_rows):
          latched = True
          continue
        fifo.append(m)
    done.add(unit)
  return results, dict(runs)
