import sys, os
sys.path.insert(0, r'D:\repos\logica'); sys.dont_write_bytecode = True
from common import concertina_lib
from tools import run_in_terminal
from compiler import universe
from parser_py import parse
rules = parse.ParseFile(open(sys.argv[1]).read())['rule']
program = universe.LogicaProgram(rules)
execs = []
for p in sys.argv[2].split(','):
  program.FormattedPredicateSql(p); execs.append(program.execution)
config, preambles, iterations, finals = concertina_lib.BuildConcertina(execs, 'duckdb')
for c in config:
  print(c['name'], c['type'], sorted(c['requires']), '|', c['action'].get('sql', '')[:90].replace('\n', ' '))
print('preambles:', len(preambles), 'finals:', finals)
