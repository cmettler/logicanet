"""SHARED, done properly: components in dependency order (callees first), and inside a recursive component one
pass of destructive unification in which every call of a member unifies with the member's own signature cells
(no copy). Compares the signatures of the predicates of the program as written with the reference's.

  python -X utf8 -B shared_scc.py <file.l> | --corpus  [--mode native|duckdb] [--out file.json]

(recursion_experiment.py's SHARED keeps the reference's inference order, which is wrong on cycles: a caller
outside the component can be typed before the component is finished.)
"""
import argparse, collections, copy, json, os, re, sys
sys.dont_write_bytecode = True
import dump_types as D
import corpus_types as C
import recursion_experiment as R
from parser_py import parse
from compiler import universe
from type_inference.research import infer, reference_algebra


def SharedScc(rules):
  typer = R.Typer(rules)
  for component, recursive in R.Components(rules):
    names = [p for p in typer.rules_of if p in set(component)]  # program order
    if recursive:
      typer.shared = set(names)
      for p in names:
        if p not in typer.signatures and p[0] != '@':
          typer.signatures[p] = {
              fv['field']: reference_algebra.TypeReference('Any')
              for fv in typer.rules_of[p][0]['head']['record']['field_value']}
    for p in names:
      typer.TypeInstance(p, p, {})
    typer.shared = set()
  typer.Finish()
  return typer


def One(text, mode):
  parse.TOO_MUCH = 'too much'
  rules = parse.ParseFile(text)['rule']
  if mode == 'duckdb':
    rules = C.ForceDuckDb(rules)
  written = [r['head']['predicate_name'] for r in rules if r['head']['predicate_name'][0] != '@']
  for r in rules:
    if r['head']['predicate_name'] == '@Make':
      written.append(r['head']['record']['field_value'][0]['value']['expression']['literal']['the_predicate'][
          'predicate_name'])
  written = list(dict.fromkeys(written))
  try:
    whole, decisions = R.WholeProgram(rules)
  except Exception as e:  # pylint: disable=broad-except
    return {'verdict': 'no whole program: %s' % type(e).__name__}
  if not decisions:
    return {'verdict': 'not recursive'}
  result = {'components': [(d['style'], sorted(d['cover'])) for d in decisions]}
  try:
    program = universe.LogicaProgram(copy.deepcopy(rules))
    if not program.typing_engine:
      return {'verdict': 'untyped'}
    ref = program.predicate_signatures
  except infer.TypeErrorCaughtException as e:
    ref = None
    result['ref_error'] = D.Clean(e)
  except Exception as e:  # pylint: disable=broad-except
    return {'verdict': 'reference fails: %s' % type(e).__name__}
  try:
    typer = SharedScc(whole)
    bad = any(R.HasBad(rs) for rs in typer.typed.values())
  except infer.TypeErrorCaughtException as e:
    bad = True
  if ref is None:
    result['verdict'] = 'both fail' if bad else 'REF fails, shared does not'
    return result
  if bad:
    result['verdict'] = 'shared fails, REF does not'
    return result
  different = {}
  for p in written:
    a = R.SignatureText(ref[p]) if p in ref else None
    b = R.SignatureText(typer.signatures[p]) if p in typer.signatures else None
    if a != b:
      different[p] = {'ref': a, 'shared': b}
  result['different'] = different
  result['verdict'] = 'same' if not different else 'different'
  return result


def main():
  ap = argparse.ArgumentParser()
  ap.add_argument('file', nargs='?')
  ap.add_argument('--corpus', action='store_true')
  ap.add_argument('--mode', default='duckdb')
  ap.add_argument('--out')
  args = ap.parse_args()
  if args.out:
    args.out = os.path.abspath(args.out)
  if not args.corpus:
    text = open(args.file, encoding='utf-8').read()
    os.chdir(D.LOGICA)
    print(json.dumps(One(text, args.mode), indent=1))
    return
  os.chdir(D.LOGICA)
  results = {}
  tally = collections.Counter()
  for corpus, rel, path in C.Programs():
    r = One(open(path, encoding='utf-8').read(), args.mode)
    tally[r['verdict']] += 1
    if r['verdict'] not in ('not recursive', 'untyped'):
      results['%s/%s' % (corpus, rel)] = r
      print('%s/%s: %s %s' % (corpus, rel, r['verdict'], json.dumps(r.get('different', ''))[:300]), flush=True)
  print(dict(tally))
  if args.out:
    json.dump(results, open(args.out, 'w', encoding='utf-8', newline='\n'), indent=1)


if __name__ == '__main__':
  main()
