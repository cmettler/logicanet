# twice.py <file.l> <Pred>: runs the reference twice (fresh connections) and says whether the rows agree.
import sys, duckdb
import ralib
from parser_py import parse
rules = ralib.ForceDuckDb(parse.ParseFile(open(sys.argv[1], encoding='utf-8').read(), import_root=r'D:\repos\logica')['rule'])
from compiler import universe
out = []
for i in range(2):
  program = universe.LogicaProgram(rules)
  rec, e, sql = ralib.Compile(program, sys.argv[2])
  results, log, runs, c = ralib.Trace([e], connection=duckdb.connect())
  out.append(results[sys.argv[2]][1])
print('same order:', out[0] == out[1], ' same bag:', sorted(map(repr, out[0])) == sorted(map(repr, out[1])))
for a, b in zip(out[0], out[1]):
  if a != b:
    print(' ', a, '|', b)
