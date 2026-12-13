"""Dumps what the reference's type inference makes of one Logica program.

  python -X utf8 -B dump_types.py <file.l> [--pred P] [--raw] [--rules REGEX] [--json OUT.json]
  python -X utf8 -B dump_types.py --text "T(1); T(2);" --pred T

Builds universe.LogicaProgram(rules) as the compiler does (recursion unfolded, functors expanded, dialect
library appended, RunTypechecker) and prints:

  (a) predicate_signature per predicate, as infer.RenderPredicateSignature renders it (built-ins left out
      unless --builtins), with the open/closed distinction made visible by TypeText;
  (b) every rule of program.rules as json.dumps([rule], sort_keys=True, indent=' '), with the 'type' dictionaries
      the inference attached (the_type is written by TypeJson: records are tagged open or closed and their keys
      are written the way reference_algebra.StrIntKey orders them);
  (c) the typing preamble (after RunTypechecker; with --pred also after compiling that predicate, because
      TypeInferenceForStructure may add definitions), and the SQL;
  (d) the type error message if there is one (ANSI colours removed).

--raw runs TypesInferenceEngine on the rules as parsed (no recursion unfolding, no functors, no library): what
the reference's algorithm does with recursion left whole.

The reference checkout is read-only: nothing is written into it (run with -B).
"""

import argparse
import copy
import json
import os
import re
import sys

sys.dont_write_bytecode = True
LOGICA = os.environ.get('LOGICA_ROOT', 'D:/repos/logica')
sys.path.insert(0, LOGICA)
os.environ.pop('LOGICA_PARSER', None)

from parser_py import parse  # noqa: E402
from compiler import universe  # noqa: E402
from compiler import rule_translate  # noqa: E402
from compiler import functors  # noqa: E402
from type_inference.research import infer  # noqa: E402
from type_inference.research import reference_algebra  # noqa: E402
from type_inference.research import types_of_builtins  # noqa: E402

ANSI = re.compile(r'\x1b\[[0-9;]*m')


def Clean(s):
  return ANSI.sub('', str(s))


def TypeText(t):
  """RenderType, but an open record is written {a: Num, ...} and a bad type keeps its two sides."""
  if isinstance(t, reference_algebra.TypeReference):
    t = reference_algebra.VeryConcreteType(t)
  if isinstance(t, str):
    return t
  if isinstance(t, reference_algebra.BadType):
    return '(%s != %s)' % (TypeText(t[0]), TypeText(t[1]))
  if isinstance(t, list):
    return '[%s]' % ', '.join(TypeText(e) for e in t)
  if isinstance(t, dict):
    fields = ['%s: %s' % (k, TypeText(v)) for k, v in sorted(t.items(), key=lambda kv: KeyOrder(kv[0]))]
    if isinstance(t, reference_algebra.OpenRecord):
      fields.append('...')
    elif not isinstance(t, reference_algebra.ClosedRecord):
      fields.append('?plain-dict?')
    return '{%s}' % ', '.join(fields)
  return '<%s %r>' % (type(t).__name__, t)


def KeyOrder(k):
  return k if isinstance(k, str) else '%03d' % k


def TypeJson(t):
  """A JSON picture of a concrete type that keeps what RenderType loses."""
  if isinstance(t, reference_algebra.TypeReference):
    return {'unresolved_reference': TypeJson(reference_algebra.VeryConcreteType(t))}
  if isinstance(t, str):
    return t
  if isinstance(t, reference_algebra.BadType):
    return {'bad': [TypeJson(e) for e in t]}
  if isinstance(t, list):
    return {'list': [TypeJson(e) for e in t]}
  if isinstance(t, dict):
    kind = ('open' if isinstance(t, reference_algebra.OpenRecord) else
            'closed' if isinstance(t, reference_algebra.ClosedRecord) else 'dict')
    return {kind: [[('#%d' % k if isinstance(k, int) else k), TypeJson(v)]
                   for k, v in sorted(t.items(), key=lambda kv: KeyOrder(kv[0]))]}
  return {'unknown': repr(t)}


def Jsonable(node):
  """The rule with 'type' dictionaries made serialisable; nothing else is changed."""
  if isinstance(node, list):
    return [Jsonable(v) for v in node]
  if isinstance(node, dict):
    result = {}
    for k, v in node.items():
      if k == 'type' and isinstance(v, dict) and 'the_type' in v:
        t = dict(v)
        t['the_type'] = TypeJson(v['the_type'])
        result[k] = t
      else:
        result[k] = Jsonable(v)
    return result
  return node


def RuleJson(rule):
  return json.dumps([Jsonable(rule)], sort_keys=True, indent=' ')


_LIBRARY_NAMES = {}


def LibraryNames(engine='duckdb'):
  if engine not in _LIBRARY_NAMES:
    from compiler import dialects
    _LIBRARY_NAMES[engine] = {
        r['head']['predicate_name'] for r in parse.ParseFile(dialects.Get(engine).LibraryProgram())['rule']}
  return _LIBRARY_NAMES[engine]


def Signatures(signature_map, builtins=False):
  builtin_names = set(types_of_builtins.TypesOfBultins())
  result = {}
  for name, signature in signature_map.items():
    if name in builtin_names and not builtins:
      continue
    result[name] = {
        'rendered': infer.RenderPredicateSignature(name, signature),
        'fields': [[('#%d' % k if isinstance(k, int) else k), TypeText(v)] for k, v in signature.items()],
    }
  return result


def Dump(text, pred=None, raw=False, builtins=False, user_flags=None):
  """Returns a dictionary: signatures, rules, preamble, error, sql."""
  result = {}
  parse.TOO_MUCH = 'too much'
  try:
    rules = parse.ParseFile(text)['rule']
  except parse.ParsingException as e:
    result['parse_error'] = Clean(e)
    return result
  if raw:
    rules = copy.deepcopy(rules)
    try:
      engine = infer.TypesInferenceEngine(rules, dialect='duckdb')
      result['order'] = [r['head']['predicate_name'] for r in engine.parsed_rules]
      result['complexities'] = dict(engine.complexities)
      engine.InferTypes()
      result['signatures'] = Signatures(engine.predicate_signature, builtins)
      result['rules'] = [[r['head']['predicate_name'], RuleJson(r)] for r in rules]
      result['preamble'] = engine.typing_preamble
      checker = infer.TypeErrorChecker(rules)
      checker.CheckForError(mode='raise')
    except infer.TypeErrorCaughtException as e:
      result['type_error'] = Clean(e)
    return result
  try:
    program = universe.LogicaProgram(rules, user_flags=user_flags or {})
  except infer.TypeErrorCaughtException as e:
    result['type_error'] = Clean(e)
    return result
  except rule_translate.RuleCompileException as e:
    result['compile_error'] = Clean(e.message if hasattr(e, 'message') else e)
    return result
  except functors.FunctorError as e:
    result['functor_error'] = Clean(e.message if hasattr(e, 'message') else e)
    return result
  result['should_typecheck'] = program.annotations.ShouldTypecheck()
  result['engine'] = program.annotations.Engine()
  if program.typing_engine:
    result['order'] = [r['head']['predicate_name'] for r in program.typing_engine.parsed_rules]
    result['complexities'] = dict(program.typing_engine.complexities)
  result['signatures'] = Signatures(program.predicate_signatures, builtins)
  result['rules'] = [[name, RuleJson(rule)] for name, rule in program.rules]
  result['preamble'] = program.typing_preamble
  result['definitions'] = dict(program.required_type_definitions)
  if pred:
    try:
      sql = program.FormattedPredicateSql(pred)
      result['sql'] = sql
      result['preamble_after_compile'] = program.typing_preamble
      result['execution_preamble'] = program.execution.preamble
    except infer.TypeErrorCaughtException as e:
      result['type_error_at_compile'] = Clean(e)
    except rule_translate.RuleCompileException as e:
      result['compile_error'] = Clean(e.message if hasattr(e, 'message') else e)
    except functors.FunctorError as e:
      result['functor_error'] = Clean(e.message if hasattr(e, 'message') else e)
  return result


def Show(result, rules_filter=None, show_rules=True, library=False, order=False, preamble=False,
         out=sys.stdout):
  w = lambda *a: print(*a, file=out)
  for key in ['parse_error', 'functor_error', 'compile_error', 'type_error', 'type_error_at_compile']:
    if key in result:
      w('== %s ==' % key)
      w(result[key])
  if 'signatures' in result:
    w('== signatures (engine %s, typecheck %s) ==' % (result.get('engine'), result.get('should_typecheck')))
    for name, s in result['signatures'].items():
      if not library and name in LibraryNames():
        continue
      w('%-60s  | %s' % (s['rendered'], ', '.join('%s: %s' % (k, v) for k, v in s['fields'])))
  if order and 'order' in result:
    w('== inference order (complexity) ==')
    w(', '.join('%s(%s)' % (p, result['complexities'].get(p)) for p in result['order']))
  if show_rules and 'rules' in result:
    w('== rules ==')
    for name, text in result['rules']:
      if rules_filter and not re.search(rules_filter, name):
        continue
      w('-- %s' % name)
      w(text)
  if preamble and 'preamble' in result:
    w('== typing preamble (after RunTypechecker) ==')
    w(result['preamble'])
  if preamble and 'preamble_after_compile' in result:
    w('== typing preamble (after compiling) ==')
    w(result['preamble_after_compile'])
  if 'sql' in result:
    w('== sql ==')
    w(result['sql'])


def main():
  ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
  ap.add_argument('file', nargs='?')
  ap.add_argument('--text')
  ap.add_argument('--pred')
  ap.add_argument('--raw', action='store_true')
  ap.add_argument('--builtins', action='store_true')
  ap.add_argument('--rules', help='only rules whose head matches this regex')
  ap.add_argument('--all-rules', action='store_true')
  ap.add_argument('--library', action='store_true', help='show the library predicates too')
  ap.add_argument('--no-sql', action='store_true')
  ap.add_argument('--order', action='store_true', help='show the inference order and complexities')
  ap.add_argument('--preamble', action='store_true', help='show the typing preamble')
  ap.add_argument('--json', help='write the whole result as JSON here')
  args = ap.parse_args()
  if args.json:
    args.json = os.path.abspath(args.json)  # before the working directory moves to the checkout
  if args.text is not None:
    text = args.text
  else:
    with open(args.file, encoding='utf-8') as f:
      text = f.read()
    os.chdir(LOGICA)  # imports are relative to the checkout
  result = Dump(text, pred=args.pred, raw=args.raw, builtins=args.builtins)
  if args.json:
    with open(args.json, 'w', encoding='utf-8', newline='\n') as f:
      json.dump(result, f, indent=1)
  if args.no_sql:
    result.pop('sql', None)
  Show(result, rules_filter=args.rules, show_rules=bool(args.rules or args.all_rules), library=args.library,
       order=args.order, preamble=args.preamble)


if __name__ == '__main__':
  main()
