"""Dumps what the reference compiler's program model makes of every program that parses.

The output is the oracle for Logicanet's program model tests (test/Logicanet.Compiler.Tests). It reads the
manifests that dump_parse.py wrote (artifacts/reference/parse and .../quirks), and for every file whose outcome is
'rules' writes <out>/<corpus>/<path>.json with:

- "annotations": universe.Annotations(rules, {}).annotations, the annotations as the reference evaluates them
  (name -> [[subject, arguments], ...] in order; values type-tagged, see Tag), or "annotations_error" with the
  message if the reference rejects them;
- "direct_args_of" and "args_of": functors.Functors(rules), the predicate names each defined predicate mentions
  directly, and their transitive closure (sorted lists), or "functors_error". As in
  LogicaProgram.UnfoldRecursion, the satellites and stop predicates of @Recursive are first written into the
  rules (InscribeOrbits), so they count as mentions; "orbits" lists what that added;
- "recursion": what the reference decides about each recursive component, as UnfoldRecursion computes it
  (RecursiveAnalysis, then the arguments UnfoldRecursions passes to the recursion library), or
  "recursion_error". The neural target rewrite (out of scope for Logicanet) is not applied first;
- "make": for programs with @Make, the rules after Functors.MakeAll (functor expansion, nil pruning, constants),
  each as json.dumps([rule], sort_keys=True, indent=' ') like dump_parse.py, in the order of extended_rules; or
  "make_error". Logicanet expands functors before it lowers recursion, so this runs MakeAll as RunMakes does, but on
  the rules as written (orbits inscribed, recursion not unfolded); the orbits are taken out of the result again.

and <out>/functions.json: the names the compiler treats as functions (expr_translate.QL.BasisFunctions()),
<out>/duckdb_library.l: the DuckDB dialect's library (dialects.Get('duckdb').LibraryProgram()), and
<out>/manifest.json. Run from the repository root with Python 3.12 after dump_parse.py:

    python -X utf8 -B tools/reference/dump_model.py --logica D:/repos/logica --out artifacts/reference/model
"""

import argparse
import copy
import json
import os
import re
import subprocess
import sys

ANSI = re.compile(r'\x1b\[[0-9;]*m')


def Tag(value):
  """JSON values as json.loads returns them, with Python's types made explicit."""
  if value is None:
    return None
  if isinstance(value, bool):
    return {'bool': value}
  if isinstance(value, int):
    return {'int': str(value)}
  if isinstance(value, float):
    return {'float': repr(value)}
  if isinstance(value, str):
    return {'str': str(value)}
  if isinstance(value, list):
    return [Tag(v) for v in value]
  if isinstance(value, dict):
    return {'dict': [[str(k), Tag(v)] for k, v in value.items()]}
  raise TypeError('Unexpected value %r' % (value,))


def Recursion(rules, universe, functors, recursion_library):
  """Runs LogicaProgram.UnfoldRecursion's analysis and records its decisions instead of the generated text.

  Returns (direct_args_of, args_of, orbits, components). Raises what the reference raises.
  """
  rules = copy.deepcopy(rules)
  before = functors.Functors(copy.deepcopy(rules)).direct_args_of
  annotations = universe.Annotations(rules, {})
  depth_map = annotations.annotations.get('@Recursive', {})
  universe.LogicaProgram.InscribeOrbits(None, rules, depth_map)
  f = functors.Functors(rules)
  orbits = {p: sorted(a - before.get(p, set())) for p, a in sorted(f.direct_args_of.items())
            if a - before.get(p, set())}
  default_mode, default_depth = ('diamond', 32) if annotations.Engine() == 'duckdb' else (None, 8)

  analysis = {}
  original_analysis = f.RecursiveAnalysis
  def Analysis(depth_map_, default_mode_, default_depth_):
    should_recurse, my_cover = original_analysis(depth_map_, default_mode_, default_depth_)
    analysis['components'] = [
        {'representative': p, 'style': style, 'members': sorted(my_cover[p]),
         'depth': Tag(depth_map_.get(p, {}).get('1', default_depth_))}
        for p, style in should_recurse.items()]
    return should_recurse, my_cover
  f.RecursiveAnalysis = Analysis

  calls = []
  def Reads(cover, direct_args_of):
    return {p: sorted(set(direct_args_of[p]) & set(cover)) for p in sorted(cover)}
  originals = {name: getattr(recursion_library, name) for name in [
      'GetRecursionFunctor', 'GetFlatRecursionFunctor', 'GetFlatIterativeRecursionFunctor',
      'GetDiamondRecursionFunctor']}
  def Vertical(depth):
    calls.append({})
    return originals['GetRecursionFunctor'](depth)
  def Flat(depth, cover, direct_args_of):
    calls.append({'visible': sorted(cover), 'reads': Reads(cover, direct_args_of)})
    return originals['GetFlatRecursionFunctor'](depth, cover, direct_args_of)
  def FlatIterative(depth, cover, direct_args_of, ignition_steps, stop):
    calls.append({'visible': sorted(cover), 'reads': Reads(cover, direct_args_of),
                  'ignition': Tag(ignition_steps), 'stop': stop,
                  'repetitions': Tag((depth + 1 - ignition_steps) // 2 + 1)})
    return originals['GetFlatIterativeRecursionFunctor'](depth, cover, direct_args_of, ignition_steps, stop)
  def Diamond(cover, direct_args_of, main, repetitions, stop, head_records=None, neural=False,
              stop_cadence=None, socratic=False):
    calls.append({'visible': sorted(cover), 'reads': Reads(cover, direct_args_of), 'main': main,
                  'order': recursion_library.DiamondOrder(cover, direct_args_of, main, stop),
                  'repetitions': Tag(repetitions), 'stop': stop, 'stop_cadence': Tag(stop_cadence),
                  'neural': neural, 'socratic': socratic,
                  'fixpoint': (not neural and not socratic and not stop and repetitions == 1000000000)})
    return originals['GetDiamondRecursionFunctor'](
        cover, direct_args_of, main, repetitions, stop, head_records=head_records, neural=neural,
        stop_cadence=stop_cadence, socratic=socratic)
  recursion_library.GetRecursionFunctor = Vertical
  recursion_library.GetFlatRecursionFunctor = Flat
  recursion_library.GetFlatIterativeRecursionFunctor = FlatIterative
  recursion_library.GetDiamondRecursionFunctor = Diamond
  try:
    f.UnfoldRecursions(depth_map, default_mode, default_depth)
  finally:
    for name, function in originals.items():
      setattr(recursion_library, name, function)

  # UnfoldRecursions skips components of depth 0 and calls the library once for each other, in order.
  pending = list(calls)
  for component in analysis['components']:
    depth = depth_map.get(component['representative'], {}).get('1', default_depth)
    component['unfolded'] = bool(depth)
    if depth:
      component['unfolding'] = pending.pop(0)
  assert not pending, pending
  direct = {p: sorted(a) for p, a in sorted(f.direct_args_of.items())}
  closure = {p: sorted(a) for p, a in sorted(f.args_of.items())}
  return direct, closure, orbits, analysis['components']


def Make(rules, universe, functors):
  """Runs RunMakes' functor expansion on the rules as written (orbits inscribed); returns the rules as JSON texts."""
  rules = copy.deepcopy(rules)
  annotations = universe.Annotations(rules, {})
  if '@Make' not in annotations.annotations:
    return None
  universe.LogicaProgram.InscribeOrbits(None, rules, annotations.annotations.get('@Recursive', {}))
  f = functors.Functors(rules)
  f.MakeAll(list(annotations.annotations['@Make'].items()))
  result = []
  for rule in f.extended_rules:
    conjunction = rule.get('body', {}).get('conjunction')
    if conjunction is not None and 'satellites' in conjunction:
      del conjunction['satellites']
      if not conjunction['conjunct']:
        del rule['body']  # InscribeOrbits gave a fact a body to hold its satellites.
    result.append(json.dumps([rule], sort_keys=True, indent=' '))
  return result


def main():
  ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
  ap.add_argument('--logica', default=r'D:\repos\logica', help='Logica checkout')
  ap.add_argument('--out', required=True, help='output directory')
  ap.add_argument('--corpora', default='artifacts/reference', help='where dump_parse.py wrote its manifests')
  args = ap.parse_args()
  if sys.flags.utf8_mode != 1:
    sys.exit('Run with -X utf8.')

  root = os.path.abspath(args.logica)
  out = os.path.abspath(args.out)
  corpora = os.path.abspath(args.corpora)
  os.environ.pop('LOGICA_PARSER', None)
  sys.dont_write_bytecode = True
  sys.path.insert(0, root)
  # pylint: disable=import-outside-toplevel
  from parser_py import parse
  from compiler import dialects
  from compiler import universe
  from compiler import functors
  from compiler import expr_translate
  from compiler import rule_translate
  from compiler.dialect_libraries import recursion_library

  commit = subprocess.run(['git', '-C', root, 'rev-parse', 'HEAD'], capture_output=True, text=True,
                          check=True).stdout.strip()
  os.makedirs(out, exist_ok=True)
  with open(os.path.join(out, 'functions.json'), 'w', encoding='utf-8', newline='\n') as f:
    json.dump(sorted(expr_translate.QL.BasisFunctions()), f, indent=1)
  with open(os.path.join(out, 'duckdb_library.l'), 'w', encoding='utf-8', newline='\n') as f:
    f.write(dialects.Get('duckdb').LibraryProgram())

  entries = []
  os.chdir(root)
  for corpus in ['parse', 'quirks']:
    with open(os.path.join(corpora, corpus, 'manifest.json'), encoding='utf-8') as f:
      manifest = json.load(f)
    sources = manifest.get('sources', manifest['reference'])
    for file in manifest['files']:
      if file['outcome'] != 'rules':
        continue
      rel = file['path']
      parse.TOO_MUCH = 'too much'
      with open(os.path.join(sources, rel), encoding='utf-8') as f:
        rules = parse.ParseFile(f.read())['rule']
      result = {}
      try:
        annotations = universe.Annotations(rules, {}).annotations
        result['annotations'] = {
            name: [[Tag(subject), Tag({k: v for k, v in values.items() if k != '__rule_text'})]
                   for subject, values in by_subject.items()]
            for name, by_subject in annotations.items()}
      except rule_translate.RuleCompileException as e:
        result['annotations_error'] = ANSI.sub('', str(e.message if hasattr(e, 'message') else e))
      if 'annotations_error' in result:
        # UnfoldRecursion stops at the same error; the graph without orbits is still the reference's.
        try:
          f = functors.Functors(rules)
          result['direct_args_of'] = {p: sorted(a) for p, a in sorted(f.direct_args_of.items())}
          result['args_of'] = {p: sorted(a) for p, a in sorted(f.args_of.items())}
        except Exception as e:  # pylint: disable=broad-except
          result['functors_error'] = '%s: %s' % (type(e).__name__, ANSI.sub('', str(e)))
      else:
        try:
          direct, closure, orbits, components = Recursion(rules, universe, functors, recursion_library)
          result['direct_args_of'] = direct
          result['args_of'] = closure
          result['orbits'] = orbits
          result['recursion'] = components
        except (functors.FunctorError, rule_translate.RuleCompileException) as e:
          result['recursion_error'] = ANSI.sub('', str(e.message if hasattr(e, 'message') else e))
        try:
          made = Make(rules, universe, functors)
          if made is not None:
            result['make'] = made
        except (functors.FunctorError, rule_translate.RuleCompileException) as e:
          result['make_error'] = ANSI.sub('', str(e.message if hasattr(e, 'message') else e))
        except Exception as e:  # pylint: disable=broad-except
          result['make_error'] = '%s: %s' % (type(e).__name__, ANSI.sub('', str(e)))
      target = os.path.join(out, corpus, rel + '.json')
      os.makedirs(os.path.dirname(target), exist_ok=True)
      with open(target, 'w', encoding='utf-8', newline='\n') as f:
        json.dump(result, f, indent=1, ensure_ascii=True)
      entries.append({'corpus': corpus, 'path': rel,
                      'annotations': 'error' if 'annotations_error' in result else 'ok',
                      'functors': 'error' if 'functors_error' in result else 'ok',
                      'recursion': ('error' if 'recursion_error' in result else
                                    len(result.get('recursion', []))),
                      'make': ('error' if 'make_error' in result else
                               'ok' if 'make' in result else 'none')})

  with open(os.path.join(out, 'manifest.json'), 'w', encoding='utf-8', newline='\n') as f:
    json.dump({'reference': root.replace('\\', '/'), 'commit': commit, 'files': entries}, f, indent=1)
  errors = sum(1 for e in entries if e['annotations'] == 'error' or e['functors'] == 'error')
  recursive = sum(1 for e in entries if e['recursion'] not in (0, 'error'))
  recursion_errors = sum(1 for e in entries if e['recursion'] == 'error')
  components = sum(e['recursion'] for e in entries if e['recursion'] != 'error')
  print('%d programs, %d with an annotation or graph error; %d recursive (%d components), %d recursion errors'
        % (len(entries), errors, recursive, components, recursion_errors))
  print('functors: %d programs expanded, %d rejected'
        % (sum(1 for e in entries if e['make'] == 'ok'), sum(1 for e in entries if e['make'] == 'error')))


if __name__ == '__main__':
  main()
