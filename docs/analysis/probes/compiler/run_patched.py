# Runs a Logica program through the reference compiler + Concertina, redirecting
# '/tmp/logical_stop_*' stop-signal files into the scratchpad (no writes elsewhere).
import sys, types, os, re
sys.dont_write_bytecode = True
sys.modules.setdefault('readline', types.ModuleType('readline'))
repo = r'D:\repos\logica'
sys.path.insert(0, repo)
scratch = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'tmpcopy').replace('\\', '/')
from parser_py import parse
from compiler import universe
from common import concertina_lib
from tools import run_in_terminal
src = open(sys.argv[1], encoding='utf-8').read()
pred = sys.argv[2]
rules = parse.ParseFile(src)['rule']
program = universe.LogicaProgram(rules)
program.FormattedPredicateSql(pred)
e = program.execution
fix = lambda s: s.replace('/tmp/logical_stop_', scratch + '/logical_stop_') if isinstance(s, str) else s
for k in list(e.table_to_export_map): e.table_to_export_map[k] = fix(e.table_to_export_map[k])
for it in e.iterations.values(): it['stop_signal'] = fix(it.get('stop_signal'))
res = concertina_lib.ExecuteLogicaProgram([e], run_in_terminal.SqlRunner('duckdb', logic_program=program), 'duckdb', display_mode='silent')
header, rows = res[pred]
print(header); [print(r) for r in sorted(rows)]
