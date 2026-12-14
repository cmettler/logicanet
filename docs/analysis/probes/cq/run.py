"""Runs a Logica program through the reference compiler and Concertina on an in-memory DuckDB (1.5.2).

  python -X utf8 -B run.py <file.l> <Pred> [--native]

Stop-signal files ('/tmp/logical_stop_*') are redirected to probes/out/tmp and deleted before the run.
Every @Engine is rewritten to "duckdb" unless --native. Nothing is written into the reference checkout.
"""
import glob, os, sys, types
sys.dont_write_bytecode = True
sys.modules.setdefault('readline', types.ModuleType('readline'))
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import cqlib
from common import concertina_lib
from tools import run_in_terminal
from compiler import universe

scratch = os.path.join(HERE, 'out', 'tmp').replace('\\', '/')
os.makedirs(scratch, exist_ok=True)
for f in glob.glob(scratch + '/logical_stop_*'):
  os.remove(f)
src = open(sys.argv[1], encoding='utf-8').read()
pred = sys.argv[2]
if os.path.abspath(sys.argv[1]).replace('\\', '/').lower().startswith(cqlib.LOGICA.lower()):
  os.chdir(cqlib.LOGICA)
rules = cqlib.Parse(src, force_duckdb='--native' not in sys.argv)
try:
  program = universe.LogicaProgram(rules)
  program.FormattedPredicateSql(pred)
except Exception as e:
  print('COMPILE ERROR %s: %s' % (type(e).__name__, cqlib.Clean(e)))
  sys.exit(1)
e = program.execution
fix = lambda s: s.replace('/tmp/logical_stop_', scratch + '/logical_stop_') if isinstance(s, str) else s
for k in list(e.table_to_export_map): e.table_to_export_map[k] = fix(e.table_to_export_map[k])
for it in e.iterations.values(): it['stop_signal'] = fix(it.get('stop_signal'))
try:
  res = concertina_lib.ExecuteLogicaProgram([e], run_in_terminal.SqlRunner('duckdb', logic_program=program), 'duckdb', display_mode='silent')
except Exception as ex:
  print('RUN ERROR %s: %s' % (type(ex).__name__, str(ex)[:600]))
  sys.exit(2)
header, rows = res[pred]
print(header)
for r in sorted(rows, key=str): print(r)
