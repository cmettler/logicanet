"""Does compiling a predicate change the types stored on the program's rules? (TypeInferenceForStructure clears
and re-infers types, but on the deep copy that ExtractRuleStructure made.) Also: what the per-rule pass adds to
the type definitions."""
import hashlib, os, sys
sys.dont_write_bytecode = True
import dump_types as D
from parser_py import parse
from compiler import universe

path, pred = os.path.abspath(sys.argv[1]), sys.argv[2]
os.chdir(D.LOGICA)
program = universe.LogicaProgram(parse.ParseFile(open(path, encoding='utf-8').read())['rule'])
digest = lambda: hashlib.md5(''.join(D.RuleJson(r) for _, r in program.rules).encode()).hexdigest()
before, definitions_before = digest(), list(program.required_type_definitions)
program.FormattedPredicateSql(pred)
after, definitions_after = digest(), list(program.required_type_definitions)
print('typed rules unchanged by compilation:', before == after)
print('definitions before: %d, after: %d, added: %s' % (
    len(definitions_before), len(definitions_after), [d for d in definitions_after if d not in definitions_before]))
