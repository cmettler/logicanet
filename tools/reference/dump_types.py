"""Dumps what the reference's type inference makes of every program that parses, typed as a DuckDB program.

The output is the oracle for Logicanet's types tests (test/Logicanet.Compiler.Tests, rung 4). It reads the manifests
that dump_parse.py wrote (artifacts/reference/parse and .../quirks). Logicanet types only DuckDB programs, so every
@Engine annotation's engine is first replaced by "duckdb" (the test does the same), and the program is built as
LogicaProgram does (recursion unfolded, functors expanded, the DuckDB library appended, RunTypechecker). For every
file whose outcome is 'rules' it writes <out>/<corpus>/<path>.json with:

- "outcome": typed | untyped (type_checking: false) | type_error | compile_error | functor_error | crash, and
  "message": the error, colours removed (type_error: the TypeErrorCaughtException's text);
- "signatures": [name, [[field, type], ...], rendered] for every predicate with rules (program, functor copies,
  unfolding machinery, library), in the order of predicate_signatures; a positional field is "#0"; type is TypeJson
  (open and closed records told apart); rendered is infer.RenderPredicateSignature;
- "rules": [head, text] for every rule of LogicaProgram.rules that is not an annotation and not one of the library's
  standard rules (below), as json.dumps([rule], sort_keys=True, indent=' ') (the format of dump_parse.py) with each
  "type": the_type (TypeJson), rendered_type, type_name, element_type_name, combine_psql_type; type_id is dropped (it
  numbers cells in walk order and nothing reads it), and so are the satellites InscribeOrbits writes into bodies. Annotation rules are never typed (and the @Ground and
  @Iteration rules the unfolding generates hold a stop-file name made from the time of day);
- "library": "standard" when the library's rules are typed as in an empty program (<out>/library_duckdb.json), else
  [head, text] for the library's rules;
- "preamble", "definitions": the typing preamble after RunTypechecker, and [rendered type, statement] in the order
  of required_type_definitions;
- "recursion": the members (cover), visible members and style of each recursive component, and "by_origin": for
  every member of an unfolded component, phase -> typed rule texts. The rules of the unfolding's machinery (P_ROne,
  P_diamond, P_ifr3, P_MultBodyAggAux_f2, NullifiedP_ifr0, ...) are listed under the predicate they are copies of,
  with every machinery name inside them mapped back to that predicate's name. Phases: "template" (P_ROne,
  P_recursive_head; a helper under its own name), "portal", "step" (P_diamond), "level<i>" (P_ifr<i>, P_fr<i>,
  P_r<i>), "final" (P), "copy<n>" (X_f<n>, a user functor's copy). A helper's copy takes the phase of the rule that
  reads it.

and <out>/library_duckdb.json, <out>/manifest.json. Run from the repository root with Python 3.12 after
dump_parse.py:

    python -X utf8 -B tools/reference/dump_types.py --logica D:/repos/logica --out artifacts/reference/types

Report 08 (docs/analysis/08-types.md) §13.7 describes the oracle; its prototype is
docs/analysis/probes/types/dump_types_corpus.py.
"""

import argparse
import collections
import copy
import json
import os
import re
import subprocess
import sys

ANSI = re.compile(r'\x1b\[[0-9;]*m')
HERE = os.path.dirname(os.path.abspath(__file__))


def Clean(text):
  return ANSI.sub('', str(text))


def KeyOrder(key):
  return key if isinstance(key, str) else '%03d' % key


def TypeJson(t, reference_algebra):
  """A JSON picture of a concrete type that keeps what RenderType loses."""
  if isinstance(t, reference_algebra.TypeReference):
    return {'unresolved_reference': TypeJson(reference_algebra.VeryConcreteType(t), reference_algebra)}
  if isinstance(t, str):
    return t
  if isinstance(t, reference_algebra.BadType):
    return {'bad': [TypeJson(e, reference_algebra) for e in t]}
  if isinstance(t, list):
    return {'list': [TypeJson(e, reference_algebra) for e in t]}
  if isinstance(t, dict):
    kind = ('open' if isinstance(t, reference_algebra.OpenRecord) else
            'closed' if isinstance(t, reference_algebra.ClosedRecord) else 'dict')
    return {kind: [[('#%d' % k if isinstance(k, int) else k), TypeJson(v, reference_algebra)]
                   for k, v in sorted(t.items(), key=lambda kv: KeyOrder(kv[0]))]}
  return {'unknown': repr(t)}


def Jsonable(node, reference_algebra):
  if isinstance(node, list):
    return [Jsonable(v, reference_algebra) for v in node]
  if isinstance(node, dict):
    result = {}
    for k, v in node.items():
      if k == 'type' and isinstance(v, dict) and 'the_type' in v:
        t = {key: value for key, value in v.items() if key != 'type_id'}
        t['the_type'] = TypeJson(v['the_type'], reference_algebra)
        result[k] = t
      else:
        result[k] = Jsonable(v, reference_algebra)
    return result
  return node


def ForceDuckDb(rules):
  for r in rules:
    if r['head']['predicate_name'] == '@Engine':
      e = r['head']['record']['field_value'][0]['value']['expression']
      if 'literal' in e and 'the_string' in e['literal']:
        e['literal']['the_string']['the_string'] = 'duckdb'
  return rules


def OriginMap(components, names):
  """machinery name -> (origin, phase), for the names of the typed program."""
  result = {}
  members = {}
  for d in components:
    for c in d['members']:
      members[c] = d

  def Classify(name):
    if name in members:
      return name, 'final'
    for suffix, phase in [('_ROne', 'template'), ('_RZero', 'read'), ('_portal', 'portal'),
                          ('_diamond', 'step'), ('_recursive_head', 'template'), ('_recursive', 'read')]:
      if name.endswith(suffix) and name[:-len(suffix)] in members:
        return name[:-len(suffix)], phase
    m = re.match(r'^(.*)_(ifr|fr|r)(\d+)$', name)
    if m and m.group(1) in members:
      return m.group(1), 'level%s' % m.group(3)
    return None

  for name in names:
    stripped = name[len('Nullified'):] if name.startswith('Nullified') else name
    c = Classify(stripped)
    if c is None:
      m = re.match(r'^(.*)_f(\d+)$', stripped)
      if m:
        inner = Classify(m.group(1))
        if inner is not None:
          c = (inner[0], 'copy%s' % m.group(2) if inner[1] in ('final', 'template') else inner[1])
    if c is not None and c != (name, 'final'):
      result[name] = c
  return result


def ByOrigin(program_rules, components, infer, rule_text):
  names = set()

  def Collect(node):
    if 'predicate_name' in node:
      names.add(node['predicate_name'])

  for _, rule in program_rules:
    infer.Walk(rule, Collect)
  origin = OriginMap(components, names)
  members = set()
  for d in components:
    members |= set(d['members'])
  result = collections.OrderedDict()
  copy_phase = {}
  for head, rule in program_rules:
    phase = origin.get(head, (None, 'final' if head in members else None))[1]

    def Readers(node, phase=phase):
      if 'predicate_name' in node and origin.get(node['predicate_name'], ('', ''))[1].startswith('copy'):
        if phase and not phase.startswith('copy'):
          copy_phase[node['predicate_name']] = phase

    infer.Walk(rule, Readers)
  for head, rule in program_rules:
    if head[0] == '@':
      continue
    if head in members:
      # A helper under its own name is the template (diamond and flat styles copy it per instance).
      d = next(d for d in components if head in d['members'])
      who, phase = head, ('template' if d['style'] != 'vertical' and head not in d['visible'] else 'final')
    elif head in origin:
      who, phase = origin[head]
      phase = copy_phase.get(head, phase)
    else:
      continue
    r = copy.deepcopy(rule)

    def Rename(node):
      if 'predicate_name' in node and node['predicate_name'] in origin:
        node['predicate_name'] = origin[node['predicate_name']][0]

    infer.Walk(r, Rename)
    result.setdefault(who, collections.OrderedDict()).setdefault(phase, []).append(rule_text(r))
  return result


def main():
  ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
  ap.add_argument('--logica', default=r'D:\repos\logica', help='Logica checkout')
  ap.add_argument('--out', required=True, help='output directory')
  ap.add_argument('--corpora', default='artifacts/reference', help='where dump_parse.py wrote its manifests')
  ap.add_argument('--only', help='only the programs whose path matches this regular expression')
  args = ap.parse_args()
  if sys.flags.utf8_mode != 1:
    sys.exit('Run with -X utf8.')

  root = os.path.abspath(args.logica)
  out = os.path.abspath(args.out)
  corpora = os.path.abspath(args.corpora)
  os.environ.pop('LOGICA_PARSER', None)
  sys.dont_write_bytecode = True
  sys.path.insert(0, root)
  sys.path.insert(0, HERE)
  # pylint: disable=import-outside-toplevel
  from parser_py import parse
  from compiler import dialects
  from compiler import universe
  from compiler import functors
  from compiler import rule_translate
  from compiler.dialect_libraries import recursion_library
  from type_inference.research import infer
  from type_inference.research import reference_algebra
  from type_inference.research import types_of_builtins
  import dump_model

  def RuleText(rule):
    rule = Jsonable(rule, reference_algebra)
    conjunction = rule.get('body', {}).get('conjunction')
    if conjunction is not None and 'satellites' in conjunction:
      # InscribeOrbits wrote the orbits of @Recursive into the body; Logicanet keeps them in the model.
      del conjunction['satellites']
      if not conjunction['conjunct']:
        del rule['body']  # InscribeOrbits gave a fact a body to hold its satellites.
    return json.dumps([rule], sort_keys=True, indent=' ')

  library_count = len(parse.ParseFile(dialects.Get('duckdb').LibraryProgram())['rule'])
  empty = universe.LogicaProgram(parse.ParseFile('@Engine("duckdb");')['rule'])
  standard = [[name, RuleText(rule)] for name, rule in empty.rules[len(empty.rules) - library_count:]]
  builtins = set(types_of_builtins.TypesOfBultins())

  def One(rules):
    rules = ForceDuckDb(rules)
    try:
      program = universe.LogicaProgram(copy.deepcopy(rules))
    except infer.TypeErrorCaughtException as e:
      return {'outcome': 'type_error', 'message': Clean(e)}
    except rule_translate.RuleCompileException as e:
      return {'outcome': 'compile_error', 'message': Clean(e.message if hasattr(e, 'message') else e)}
    except functors.FunctorError as e:
      return {'outcome': 'functor_error', 'message': Clean(e.message if hasattr(e, 'message') else e)}
    except SystemExit:
      return {'outcome': 'crash', 'message': 'SystemExit'}
    except RecursionError:
      return {'outcome': 'crash', 'message': 'RecursionError'}
    except Exception as e:  # pylint: disable=broad-except
      return {'outcome': 'crash', 'message': '%s: %s' % (type(e).__name__, Clean(e)[:300])}
    if not program.typing_engine:
      return {'outcome': 'untyped'}
    result = {'outcome': 'typed'}
    defined = {name for name, _ in program.rules}
    result['signatures'] = [
        [name, [[('#%d' % k if isinstance(k, int) else k),
                 TypeJson(reference_algebra.VeryConcreteType(v), reference_algebra)]
                for k, v in signature.items()],
         infer.RenderPredicateSignature(name, signature)]
        for name, signature in program.predicate_signatures.items()
        if name in defined or name not in builtins]
    texts = [[name, RuleText(rule)] for name, rule in program.rules if name[0] != '@']
    wanted = collections.Counter(text for _, text in standard)
    own = []
    for name, text in texts:
      if wanted[text] > 0:
        wanted[text] -= 1
      else:
        own.append([name, text])
    if sum(wanted.values()) == 0:
      result['rules'], result['library'] = own, 'standard'
    else:
      library_names = {name for name, _ in standard}
      result['rules'] = [[name, text] for name, text in texts if name not in library_names]
      result['library'] = [[name, text] for name, text in texts if name in library_names]
    result['preamble'] = program.typing_preamble
    result['definitions'] = [[k, v] for k, v in program.required_type_definitions.items()]
    try:
      components = dump_model.Recursion(rules, universe, functors, recursion_library)[3]
    except Exception:  # pylint: disable=broad-except
      components = []
    unfolded = [c for c in components if c['unfolded']]
    if unfolded:
      for c in unfolded:
        c['visible'] = c['unfolding'].get('visible', [m for m in c['members'] if '_MultBodyAggAux' not in m])
      result['recursion'] = [{'members': c['members'], 'visible': c['visible'], 'style': c['style']}
                             for c in unfolded]
      result['by_origin'] = ByOrigin(program.rules, unfolded, infer, RuleText)
    return result

  commit = subprocess.run(['git', '-C', root, 'rev-parse', 'HEAD'], capture_output=True, text=True,
                          check=True).stdout.strip()
  os.makedirs(out, exist_ok=True)
  with open(os.path.join(out, 'library_duckdb.json'), 'w', encoding='utf-8', newline='\n') as f:
    json.dump(standard, f, indent=1)

  entries = []
  tally = collections.Counter()
  os.chdir(root)
  for corpus in ['parse', 'quirks']:
    with open(os.path.join(corpora, corpus, 'manifest.json'), encoding='utf-8') as f:
      manifest = json.load(f)
    sources = manifest.get('sources', manifest['reference'])
    for file in manifest['files']:
      if file['outcome'] != 'rules':
        continue
      rel = file['path']
      if args.only and not re.search(args.only, rel):
        continue
      parse.TOO_MUCH = 'too much'
      with open(os.path.join(sources, rel), encoding='utf-8') as f:
        rules = parse.ParseFile(f.read())['rule']
      result = One(rules)
      target = os.path.join(out, corpus, rel + '.json')
      os.makedirs(os.path.dirname(target), exist_ok=True)
      with open(target, 'w', encoding='utf-8', newline='\n') as f:
        json.dump(result, f, indent=1, ensure_ascii=True)
      tally[result['outcome']] += 1
      entries.append({'corpus': corpus, 'path': rel, 'outcome': result['outcome'],
                      'recursive': 'by_origin' in result,
                      'library': result.get('library') == 'standard' if 'library' in result else None})

  with open(os.path.join(out, 'manifest.json'), 'w', encoding='utf-8', newline='\n') as f:
    json.dump({'reference': root.replace('\\', '/'), 'commit': commit, 'files': entries}, f, indent=1)
  print('%d programs: %s; %d with unfolded recursion' % (
      len(entries), ', '.join('%d %s' % (n, k) for k, n in sorted(tally.items())),
      sum(1 for e in entries if e['recursive'])))


if __name__ == '__main__':
  main()
