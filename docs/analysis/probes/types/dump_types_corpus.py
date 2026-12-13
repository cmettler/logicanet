"""Prototype of the oracle for Logicanet's types rung: what the reference's type inference makes of every
program of the two corpora. (Proposed as tools/reference/dump_types.py; see report 08, section 12.)

  python -X utf8 -B dump_types_corpus.py --out <dir> [--mode duckdb|native] [--only REGEX]

For every program that parses it writes <out>/<corpus>/<path>.json:

  "outcome"      typed | untyped | type_error | compile_error | functor_error | crash
  "message"      the error text, colours removed (type_error: str(TypeErrorCaughtException))
  "engine"       the engine the program was typed for
  "signatures"   [name, [[field, type], ...], rendered] for every predicate with rules, in the order of
                 predicate_signature; field is "#0" for a positional one; type is TypeJson (open and closed
                 records told apart); rendered is infer.RenderPredicateSignature
  "rules"        [head, text]: every rule of LogicaProgram.rules that is not an annotation and not the
                 library's, as json.dumps([rule], sort_keys=True, indent=' ') with its "type" dictionaries:
                 the_type (TypeJson), rendered_type, type_name, element_type_name. type_id is dropped (it
                 numbers the cells in walk order and nothing reads it)
  "library"      "standard" if the library's rules are typed as in an empty program (library_<engine>.json),
                 else those rules
  "preamble"     LogicaProgram.typing_preamble after RunTypechecker
  "definitions"  [rendered type, statement] in the order of required_type_definitions
  "recursion"    the reference's decision per recursive component: style, depth, members, order of a round
  "by_origin"    for the predicates of unfolded recursive components: origin -> phase -> typed rules, where
                 the rules of the machinery (P_ROne, P_diamond, P_ifr3, P_MultBodyAggAux_f2, ...) are listed
                 under the predicate of the program as written they are copies of, with every machinery name
                 inside them mapped back to that predicate's name. Phases: "template" (P_ROne,
                 X_recursive_head), "portal", "step" (P_diamond), "level<i>" (P_ifr<i>, P_fr<i>, P_r<i>),
                 "final" (P), "copy<n>" (X_f<n>: a user functor's copy of a member).

--mode duckdb first replaces the engine of every @Engine annotation by "duckdb" (so that the 351 programs are
typed as DuckDB programs); --mode native types the program as written (only duckdb, psql and clickhouse
programs are typed). Nothing is written into the reference checkout.
"""

import argparse
import collections
import copy
import json
import os
import re
import sys

sys.dont_write_bytecode = True
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import dump_types as D  # noqa: E402
import corpus_types as C  # noqa: E402
import recursion_experiment as R  # noqa: E402

from parser_py import parse  # noqa: E402
from compiler import universe  # noqa: E402
from compiler import rule_translate  # noqa: E402
from compiler import functors  # noqa: E402
from type_inference.research import infer  # noqa: E402
from type_inference.research import types_of_builtins  # noqa: E402


def Jsonable(node):
  if isinstance(node, list):
    return [Jsonable(v) for v in node]
  if isinstance(node, dict):
    result = {}
    for k, v in node.items():
      if k == 'type' and isinstance(v, dict) and 'the_type' in v:
        t = {key: value for key, value in v.items() if key != 'type_id'}
        t['the_type'] = D.TypeJson(v['the_type'])
        result[k] = t
      else:
        result[k] = Jsonable(v)
    return result
  return node


def RuleText(rule):
  return json.dumps([Jsonable(rule)], sort_keys=True, indent=' ')


def Decisions(rules):
  """The reference's decisions, without building the whole program (WholeProgram's recorder alone)."""
  try:
    return R.WholeProgram(rules)[1]
  except Exception:  # pylint: disable=broad-except
    return None


def OriginMap(decisions, names):
  """machinery name -> (origin, phase), for the names of the typed program."""
  result = {}
  members = {}
  for d in decisions:
    for c in d['cover']:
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
    if c is not None and (c != (name, 'final')):
      result[name] = c
  return result


def ByOrigin(program_rules, decisions):
  names = set()
  def Collect(node):
    if 'predicate_name' in node:
      names.add(node['predicate_name'])
  for _, rule in program_rules:
    infer.Walk(rule, Collect)
  origin = OriginMap(decisions, names)
  members = set()
  for d in decisions:
    members |= d['cover']
  result = collections.OrderedDict()
  # A helper's copy (P_MultBodyAggAux_f2) belongs to the phase of the rule that reads it.
  copy_phase = {}
  for head, rule in program_rules:
    phase = origin.get(head, (None, 'final' if head in members else None))[1]
    def Readers(node):
      if 'predicate_name' in node and origin.get(node['predicate_name'], ('', ''))[1].startswith('copy'):
        if phase and not phase.startswith('copy'):
          copy_phase[node['predicate_name']] = phase
    infer.Walk(rule, Readers)
  for head, rule in program_rules:
    if head in members:
      # A helper under its own name is the template (diamond and flat styles copy it per instance).
      d = next(d for d in decisions if head in d['cover'])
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
    result.setdefault(who, collections.OrderedDict()).setdefault(phase, []).append(RuleText(r))
  return result


_LIBRARY = {}


def LibraryCount(engine):
  from compiler import dialects
  return len(parse.ParseFile(dialects.Get(engine).LibraryProgram())['rule'])


def StandardLibrary(engine, building=[]):
  """The typed library rules of an otherwise empty program."""
  if engine not in _LIBRARY:
    if building:
      return None
    building.append(engine)
    program = universe.LogicaProgram(parse.ParseFile('@Engine("%s");' % engine)['rule'])
    building.pop()
    count = LibraryCount(engine)
    _LIBRARY[engine] = [[name, RuleText(rule)] for name, rule in program.rules[len(program.rules) - count:]]
  return _LIBRARY[engine]


def One(path, mode):
  result = {}
  parse.TOO_MUCH = 'too much'
  with open(path, encoding='utf-8') as f:
    rules = parse.ParseFile(f.read())['rule']
  if mode == 'duckdb':
    rules = C.ForceDuckDb(rules)
  try:
    program = universe.LogicaProgram(copy.deepcopy(rules))
  except infer.TypeErrorCaughtException as e:
    return {'outcome': 'type_error', 'message': D.Clean(e)}
  except rule_translate.RuleCompileException as e:
    return {'outcome': 'compile_error', 'message': D.Clean(e.message if hasattr(e, 'message') else e)}
  except functors.FunctorError as e:
    return {'outcome': 'functor_error', 'message': D.Clean(e.message if hasattr(e, 'message') else e)}
  except SystemExit:
    return {'outcome': 'crash', 'message': 'SystemExit'}
  except RecursionError:
    return {'outcome': 'crash', 'message': 'RecursionError'}
  except Exception as e:  # pylint: disable=broad-except
    return {'outcome': 'crash', 'message': '%s: %s' % (type(e).__name__, D.Clean(e)[:300])}
  result['engine'] = program.annotations.Engine()
  if not program.typing_engine:
    result['outcome'] = 'untyped'
    return result
  result['outcome'] = 'typed'
  builtins = set(types_of_builtins.TypesOfBultins())
  defined = {name for name, _ in program.rules}
  result['signatures'] = [
      [name, [[('#%d' % k if isinstance(k, int) else k), D.TypeJson(infer.reference_algebra.VeryConcreteType(v))]
              for k, v in signature.items()],
       infer.RenderPredicateSignature(name, signature)]
      for name, signature in program.predicate_signatures.items()
      if name in defined or name not in builtins]
  # The dialect library's rules are typed the same way in nearly every program: they are written once
  # (library_<engine>.json) and a program only says whether it holds exactly those. (They are not simply the
  # last rules of the program: later passes append @Ground rules and copies of portals after them.)
  # Annotation rules are left out: they are never typed, and the @Ground and @Iteration rules that the
  # unfolding generates hold a stop-file name made from the time of day.
  texts = [[name, RuleText(rule)] for name, rule in program.rules if name[0] != '@']
  standard = StandardLibrary(result['engine'])
  if standard is None:
    result['rules'], result['library'] = texts, 'standard'
  else:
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
      names = {name for name, _ in standard}
      result['rules'] = [[name, text] for name, text in texts if name not in names]
      result['library'] = [[name, text] for name, text in texts if name in names]
  result['preamble'] = program.typing_preamble
  result['definitions'] = [[k, v] for k, v in program.required_type_definitions.items()]
  unfolded = any(re.search(r'_ROne$|_recursive_head$', name) for name, _ in program.rules)
  decisions = Decisions(rules) if unfolded else None
  if decisions:
    result['recursion'] = [
        {'style': d['style'], 'depth': d['depth'], 'members': sorted(d['cover']),
         'order': d.get('order'), 'ignition': d.get('ignition'),
         'socratic': d.get('socratic', False), 'neural': d.get('neural', False)} for d in decisions]
    result['by_origin'] = ByOrigin(program.rules, decisions)
  return result


def main():
  ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
  ap.add_argument('--out', required=True)
  ap.add_argument('--mode', default='duckdb', choices=['native', 'duckdb'])
  ap.add_argument('--only')
  args = ap.parse_args()
  out = os.path.abspath(args.out)
  os.chdir(D.LOGICA)
  entries = []
  tally = collections.Counter()
  for corpus, rel, path in C.Programs():
    if args.only and not re.search(args.only, rel):
      continue
    result = One(path, args.mode)
    target = os.path.join(out, corpus, rel + '.json')
    os.makedirs(os.path.dirname(target), exist_ok=True)
    with open(target, 'w', encoding='utf-8', newline='\n') as f:
      json.dump(result, f, indent=1)
    tally[result['outcome']] += 1
    unmapped = 0
    if 'by_origin' in result:
      mapped = sum(len(rs) for phases in result['by_origin'].values() for rs in phases.values())
      phases = sorted({p for ph in result['by_origin'].values() for p in ph})
    else:
      mapped, phases = 0, []
    tally['library ' + ('standard' if result.get('library') == 'standard' else
                        'own' if 'library' in result else '-')] += 1
    entries.append({'corpus': corpus, 'path': rel, 'outcome': result['outcome'],
                    'rules': len(result.get('rules', [])), 'recursive_rules': mapped, 'phases': phases})
  for engine, texts in _LIBRARY.items():
    with open(os.path.join(out, 'library_%s.json' % engine), 'w', encoding='utf-8', newline='\n') as f:
      json.dump(texts, f, indent=1)
  with open(os.path.join(out, 'manifest.json'), 'w', encoding='utf-8', newline='\n') as f:
    json.dump({'reference': D.LOGICA, 'mode': args.mode, 'files': entries}, f, indent=1)
  print(dict(tally))


if __name__ == '__main__':
  main()
