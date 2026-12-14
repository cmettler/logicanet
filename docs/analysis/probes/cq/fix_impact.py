"""What changes in the corpus if `global done` (rule_translate.py:349) is `nonlocal done`, i.e. if record
destructuring counts as progress of the elimination loop?

Patches RuleStructure.ElliminateInternalVariables in this process (source text of the method with that one word
changed, compiled in the module's namespace; the checkout is not touched), runs dump_cq.py's main into
out/dump_cq_fixed and compares every rule with out/dump_cq.

  python -X utf8 -B fix_impact.py
"""
import inspect, json, os, runpy, sys, textwrap
HERE = os.path.dirname(os.path.abspath(__file__))
sys.dont_write_bytecode = True
sys.path.insert(0, 'D:/repos/logica')
from compiler import rule_translate
src = textwrap.dedent(inspect.getsource(rule_translate.RuleStructure.ElliminateInternalVariables))
assert src.count('global done') == 1
ns = {}
exec(compile(src.replace('global done', 'nonlocal done'), 'patched_elliminate', 'exec'), rule_translate.__dict__, ns)
rule_translate.RuleStructure.ElliminateInternalVariables = ns['ElliminateInternalVariables']
sys.argv = ['dump_cq.py', '--out', os.path.join(HERE, 'out', 'dump_cq_fixed')] + sys.argv[1:]
try:
  runpy.run_path(os.path.join(HERE, 'dump_cq.py'), run_name='__main__')
except SystemExit:
  pass
a_root, b_root = os.path.join(HERE, 'out', 'dump_cq'), os.path.join(HERE, 'out', 'dump_cq_fixed')
m = json.load(open(os.path.join(b_root, 'manifest.json'), encoding='utf-8'))
changed = 0
rules = 0
for e in m['files']:
  a = json.load(open(os.path.join(a_root, e['corpus'], e['path'] + '.json'), encoding='utf-8'))
  b = json.load(open(os.path.join(b_root, e['corpus'], e['path'] + '.json'), encoding='utf-8'))
  if a.get('outcome') != b.get('outcome'):
    print('OUTCOME', e['path'], a.get('outcome'), b.get('outcome'))
  for pa, pb in zip(a.get('predicates', []), b.get('predicates', [])):
    for ra, rb in zip(pa['rules'], pb['rules']):
      rules += 1
      if ra != rb:
        changed += 1
        if changed <= 12:
          print('CHANGED %s %s: %s -> %s' % (e['path'], pa['name'],
                                           (ra.get('error') or {}).get('message', 'ok')[:90],
                                           (rb.get('error') or {}).get('message', 'ok')[:90]))
print('%d rules compared, %d changed' % (rules, changed))
