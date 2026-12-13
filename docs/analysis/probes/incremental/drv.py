import sys
sys.dont_write_bytecode = True
sys.path.insert(0, 'D:/repos/logica')
from parser_py import parse
from compiler import universe
src = open(sys.argv[1]).read()
rules = parse.ParseFile(src)['rule']
p = universe.LogicaProgram(rules)
for pred in sys.argv[2:]:
    print('-- ====', pred)
    print(p.FormattedPredicateSql(pred))
