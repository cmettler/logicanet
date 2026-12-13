import sys, types, os, time, cProfile, pstats, io
sys.dont_write_bytecode = True
sys.modules.setdefault('readline', types.ModuleType('readline'))
sys.path.insert(0, r'D:\repos\logica')
from parser_py import parse
from compiler import universe
src = open(sys.argv[1], encoding='utf-8').read(); pred = sys.argv[2]
rules = parse.ParseFile(src)['rule']
pr = cProfile.Profile(); pr.enable()
t1 = time.time(); program = universe.LogicaProgram(rules); t2 = time.time()
sql = program.FormattedPredicateSql(pred); t3 = time.time()
pr.disable()
print('user rules %d, total rules after expansion %d, sql chars %d' % (len(rules), len(program.rules), len(sql)))
print('LogicaProgram() %.3fs  FormattedPredicateSql %.3fs' % (t2-t1, t3-t2))
s = io.StringIO(); pstats.Stats(pr, stream=s).sort_stats('cumulative').print_stats(60)
keep = [l for l in s.getvalue().split('\n') if ('compiler' in l or 'infer' in l or 'copy.py' in l or 'reference_algebra' in l or 'parse.py:1782' in l or 'parse.py:1440' in l)]
print('\n'.join(l.replace('D:\\repos\\logica\\', '').replace('<home>\\AppData\\Roaming\\uv\\python\\cpython-3.12-windows-x86_64-none\\Lib\\', '')[:140] for l in keep[:40]))
