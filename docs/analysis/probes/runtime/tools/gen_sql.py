import sys
sys.path.insert(0, r'D:\repos\logica'); sys.dont_write_bytecode = True
from compiler import universe
from parser_py import parse
import time
rules = parse.ParseFile(open(sys.argv[1]).read())['rule']
t = time.time()
program = universe.LogicaProgram(rules)
sql = program.FormattedPredicateSql(sys.argv[2])
sys.stderr.write('compile %.2fs, %d chars, iterations=%s\n' % (time.time() - t, len(sql), list(program.execution.iterations)))
open(sys.argv[3], 'w', encoding='utf-8').write(sql)
