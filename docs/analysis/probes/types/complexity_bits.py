"""How large do the 'complexities' that order the inference get? (1 + sum over dependencies, so they count paths.)"""
import os, sys
sys.dont_write_bytecode = True
import dump_types as D
import corpus_types as C
from parser_py import parse
from compiler import universe

os.chdir(D.LOGICA)
rows = []
for corpus, rel, path in C.Programs():
  parse.TOO_MUCH = 'too much'
  try:
    program = universe.LogicaProgram(parse.ParseFile(open(path, encoding='utf-8').read())['rule'])
  except BaseException:
    continue
  if not program.typing_engine:
    continue
  c = program.typing_engine.complexities
  top = max(c.values())
  rows.append((top.bit_length(), '%s/%s' % (corpus, rel), max(c, key=c.get), len(c)))
rows.sort(reverse=True)
print('typed programs: %d; complexities over 2^63: %d; over 2^31: %d' % (
    len(rows), sum(1 for r in rows if r[0] > 63), sum(1 for r in rows if r[0] > 31)))
for r in rows[:8]:
  print('  %4d bits  %-60s max at %s (%d predicates)' % r)
