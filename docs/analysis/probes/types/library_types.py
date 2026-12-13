"""Where do the record types of an empty program's preamble come from? Lists every typed node of the DuckDB
library rules whose type is a fully defined record, with its rule."""
import collections, sys
sys.dont_write_bytecode = True
import dump_types as D
from parser_py import parse
from compiler import universe
from type_inference.research import infer

program = universe.LogicaProgram(parse.ParseFile('@Engine("duckdb");')['rule'])
found = collections.OrderedDict()
for name, rule in program.rules:
  def Act(node):
    if 'type' in node and 'type_name' in node['type']:
      found.setdefault((node['type']['type_name'], node['type']['rendered_type']), collections.OrderedDict())[
          '%s: %s' % (name, node.get('expression_heritage', '?'))] = 1
  infer.Walk(rule, Act)
for (type_name, rendered), where in found.items():
  print('%s  %s' % (type_name, rendered))
  for w in where:
    print('     ' + str(w).replace('\n', ' ')[:110])
print(program.typing_preamble)
print('keys of required_type_definitions:', list(program.required_type_definitions))
