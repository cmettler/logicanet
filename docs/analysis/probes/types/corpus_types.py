"""Runs the reference's type inference over the two corpora and reports what happens to each program.

  python -X utf8 -B corpus_types.py --mode native|duckdb [--out out/corpus_native.json] [--only REGEX]

It reads the manifests that Logicanet's tools/reference/dump_parse.py wrote (artifacts/reference/parse and
.../quirks) and, for every program that parses (351), builds universe.LogicaProgram.

  native   the program as written: typed when its engine type-checks (duckdb, psql, clickhouse)
  duckdb   every @Engine annotation's engine is replaced by "duckdb" first, so that all programs are typed as
           DuckDB programs (recursion defaults, library, dialect)

Per program: outcome (typed / untyped / type_error / the exception), seconds spent in RunTypechecker, number of
rules typed, number of infer.Walk calls, signatures of the predicates that are not built-ins, a digest of the
typed rules and of the preamble. Nothing is written into the reference checkout.
"""

import argparse
import collections
import hashlib
import json
import os
import re
import sys
import time

sys.dont_write_bytecode = True
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import dump_types as D  # noqa: E402  (puts the reference on sys.path)

from parser_py import parse  # noqa: E402
from compiler import universe  # noqa: E402
from compiler import rule_translate  # noqa: E402
from compiler import functors  # noqa: E402
from type_inference.research import infer  # noqa: E402

ARTIFACTS = os.environ.get('LOGICANET_ARTIFACTS', 'D:/repos/logicanet/artifacts/reference')


def Programs():
  for corpus in ['parse', 'quirks']:
    with open(os.path.join(ARTIFACTS, corpus, 'manifest.json'), encoding='utf-8') as f:
      manifest = json.load(f)
    sources = manifest.get('sources', manifest['reference'])
    for file in manifest['files']:
      if file['outcome'] == 'rules':
        yield corpus, file['path'], os.path.join(sources, file['path'])


def ForceDuckDb(rules):
  for r in rules:
    if r['head']['predicate_name'] == '@Engine':
      e = r['head']['record']['field_value'][0]['value']['expression']
      if 'literal' in e and 'the_string' in e['literal']:
        e['literal']['the_string']['the_string'] = 'duckdb'
  return rules


class WalkCounter:
  """Counts infer.Walk calls and the seconds RunTypechecker takes."""

  def __init__(self):
    self.calls = 0
    self.seconds = 0.0
    self.original_walk = infer.Walk
    self.original_run = universe.LogicaProgram.RunTypechecker

  def __enter__(self):
    counter = self
    original_walk = self.original_walk
    def Walk(node, act):
      counter.calls += 1
      if isinstance(node, list):
        for v in node:
          Walk(v, act)
      if isinstance(node, dict):
        act(node)
        for k in node:
          if k != 'type':
            Walk(node[k], act)
    infer.Walk = Walk
    original_run = self.original_run
    def Run(program):
      start = time.perf_counter()
      try:
        return original_run(program)
      finally:
        counter.seconds += time.perf_counter() - start
    universe.LogicaProgram.RunTypechecker = Run
    return self

  def __exit__(self, *unused):
    infer.Walk = self.original_walk
    universe.LogicaProgram.RunTypechecker = self.original_run


def One(path, mode):
  result = {}
  parse.TOO_MUCH = 'too much'
  with open(path, encoding='utf-8') as f:
    text = f.read()
  rules = parse.ParseFile(text)['rule']
  if mode == 'duckdb':
    rules = ForceDuckDb(rules)
  with WalkCounter() as counter:
    try:
      program = universe.LogicaProgram(rules)
    except infer.TypeErrorCaughtException as e:
      result['outcome'] = 'type_error'
      result['message'] = D.Clean(e)
    except rule_translate.RuleCompileException as e:
      result['outcome'] = 'compile_error'
      result['message'] = D.Clean(e.message if hasattr(e, 'message') else e)
    except functors.FunctorError as e:
      result['outcome'] = 'functor_error'
      result['message'] = D.Clean(e.message if hasattr(e, 'message') else e)
    except SystemExit:
      result['outcome'] = 'exit'
    except RecursionError as e:
      result['outcome'] = 'crash'
      result['message'] = 'RecursionError'
    except Exception as e:  # pylint: disable=broad-except
      result['outcome'] = 'crash'
      result['message'] = '%s: %s' % (type(e).__name__, D.Clean(e)[:300])
    else:
      if not program.typing_engine:
        result['outcome'] = 'untyped'
        result['engine'] = program.annotations.Engine()
      else:
        result['outcome'] = 'typed'
        result['engine'] = program.annotations.Engine()
        result['rules'] = len(program.rules)
        signatures = D.Signatures(program.predicate_signatures)
        result['signatures'] = {k: v['rendered'] for k, v in signatures.items()}
        digest = hashlib.md5()
        for _, rule in program.rules:
          digest.update(D.RuleJson(rule).encode())
        result['rules_md5'] = digest.hexdigest()
        result['preamble_md5'] = hashlib.md5(program.typing_preamble.encode()).hexdigest()
        result['definitions'] = len(program.required_type_definitions)
  result['walks'] = counter.calls
  result['seconds'] = round(counter.seconds, 4)
  return result


def main():
  ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
  ap.add_argument('--mode', default='native', choices=['native', 'duckdb'])
  ap.add_argument('--out')
  ap.add_argument('--only')
  args = ap.parse_args()
  if args.out:
    args.out = os.path.abspath(args.out)
  os.chdir(D.LOGICA)
  results = {}
  outcomes = collections.Counter()
  for corpus, rel, path in Programs():
    if args.only and not re.search(args.only, rel):
      continue
    start = time.perf_counter()
    r = One(path, args.mode)
    r['total_seconds'] = round(time.perf_counter() - start, 4)
    results['%s/%s' % (corpus, rel)] = r
    outcomes[r['outcome']] += 1
    print('%-12s %7.2fs %8d walks  %s/%s  %s' % (
        r['outcome'], r['seconds'], r['walks'], corpus, rel,
        (r.get('message', '') or '').replace('\n', ' | ')[:160]), flush=True)
  print(dict(outcomes))
  if args.out:
    with open(args.out, 'w', encoding='utf-8', newline='\n') as f:
      json.dump(results, f, indent=1)


if __name__ == '__main__':
  main()
