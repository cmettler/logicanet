"""Equivalent of `logica.py <plan.json> execute` (tools/plan_exec.py), with the stop file
redirected from /tmp to the scratchpad (on a copy of the plan)."""
import sys, os, json
sys.path.insert(0, r'D:\repos\logica'); sys.dont_write_bytecode = True
from tools import plan_exec
here = os.path.dirname(os.path.abspath(__file__)).replace('\\', '/')
text = open(sys.argv[1], encoding='utf-8').read().replace('/tmp/logical_stop_', here + '/logical_stop_')
tmp = os.path.join(here, 'patched_plan.json')
open(tmp, 'w', encoding='utf-8').write(text)
for i in range(int(sys.argv[2]) if len(sys.argv) > 2 else 1):
  header, rows = plan_exec.Exec(tmp)
  print('run', i + 1, header, len(rows), 'rows', rows[:3])
