#!/usr/bin/python
#
# Copyright 2026 Google LLC (the functions called); the driver is Logicanet's.
#
# Licensed under the Apache License, Version 2.0 (the "License");
# you may not use this file except in compliance with the License.
# You may obtain a copy of the License at
#
#      http://www.apache.org/licenses/LICENSE-2.0
"""The reference's extension functions on random inputs: the oracle of Logicanet.Functions (F9).

    python -X utf8 -B tools/reference/dump_functions.py --logica D:/repos/logica --out artifacts/reference/functions

Imports examples/extensions/{timeline,tkp,mergekv}.py of the checkout (typed Python that the reference compiles to
a DuckDB extension, unchanged), calls each exported function, wrapper, semigroup and unwrapper on random inputs
from a fixed seed, and writes one JSON file per extension: a list of cases {function, args, result} (or error).

Two differences between the Python and the compiled C++ the reference runs are modelled here, so that the oracle is
what DuckDB returns:
- TimelineRender prints numbers as C++'s stream does (%g, six significant digits: 1, not 1.0);
- MergeKV indexes its second list before checking its end (undefined in C++, an IndexError in Python); its cases
  avoid inputs where that matters, and the C# port checks the end first.
"""

import argparse
import json
import math
import os
import random
import sys


def KeyValues(module, pairs):
  result = []
  for arg, value in pairs:
    e = module.KeyValue()
    e.arg = arg
    e.value = value
    result.append(e)
  return result


def Plain(value):
  if isinstance(value, list):
    return [Plain(v) for v in value]
  if hasattr(value, '__dict__'):
    return {k: Plain(v) for k, v in vars(value).items()}
  if isinstance(value, float) and (math.isnan(value) or math.isinf(value)):
    return repr(value)
  return value


def RandomNumber(rng):
  return rng.choice([float(rng.randint(-3, 20)), round(rng.uniform(-5, 25), rng.randint(0, 3)), rng.choice([0.5, 1.0, 2.0])])


def RandomPulse(rng):
  return [(RandomNumber(rng), rng.choice([1.0, -1.0, 2.0, 0.5, -3.0])) for _ in range(rng.randint(0, 6))]


def RandomTimeline(rng):
  intervals = []
  for _ in range(rng.randint(0, 5)):
    start = float(rng.randint(0, 30))
    intervals.append((start, start + float(rng.randint(0, 6))))
  return intervals


def Timeline(module, rng, cases, count):
  def Case(name, args, call):
    cases.append({'function': name, 'args': args, 'result': Plain(call())})

  for _ in range(count):
    a, b = RandomPulse(rng), RandomPulse(rng)
    s = RandomNumber(rng)
    t1, t2 = RandomTimeline(rng), RandomTimeline(rng)
    Case('PulseAdd', [a, b], lambda: module.PulseAdd(KeyValues(module, a), KeyValues(module, b)))
    Case('PulseMult', [a, s], lambda: module.PulseMult(KeyValues(module, a), s))
    Case('PulseSum', [a], lambda: module.PulseSum(KeyValues(module, a)))
    Case('Threshold', [a, s], lambda: module.Threshold(KeyValues(module, a), s))
    Case('TimelineUnion', [t1, t2], lambda: module.TimelineUnion(KeyValues(module, t1), KeyValues(module, t2)))
    Case('TimelineIntersect', [t1, t2], lambda: module.TimelineIntersect(KeyValues(module, t1), KeyValues(module, t2)))
    Case('TimelineToPulse', [t1], lambda: module.TimelineToPulse(KeyValues(module, t1)))
    Case('PulseConcat', [a, b], lambda: module.PulseConcat(KeyValues(module, a), KeyValues(module, b)))
    Case('TimelineUnionFinalize', [a], lambda: module.TimelineUnionFinalize(KeyValues(module, a)))
    Case('TimelineIntersectAgg', [t1, t2], lambda: module.TimelineIntersectAgg(KeyValues(module, t1), KeyValues(module, t2)))
    # The compiled extension prints a double with C++'s stream: %g, six significant digits, an exponent from 1e+06
    # and below 1e-04; numbers where that differs from Python's str are mixed in.
    tricky = [1234567.0, 0.1234567, 1e-05, 0.0001, 2.5e+20, -0.0, 100000.0, 1000000.0, 123456.5, -7.25e-07, 1.0 / 3.0]
    rendered = [(arg, value) for arg, value in t1 + a] + [(rng.choice(tricky), rng.choice(tricky)) for _ in range(rng.randint(0, 2))]
    cases.append({'function': 'TimelineRender', 'args': [rendered],
                  'result': ', '.join('%g->%g' % (arg, value) for arg, value in rendered)})


def Facts(module, facts):
  result = []
  for predicate, args, probability in facts:
    f = module.Fact()
    f.predicate = predicate
    f.args = args
    f.probability = probability
    result.append(f)
  return result


def Proofs(module, proofs):
  return [module.NewProof(Facts(module, facts)) for facts in proofs]


def RandomProofs(rng):
  names = ['E', 'F', 'e', 'Edge', 'Ä']
  args = ['["a","b"]', '["b","c"]', '["a","c"]', '[1,2]', '["x"]', '["\U0001f600"]', '["\uff21"]']
  probabilities = [0.5, 0.25, 0.9, 0.1, 0.8, 1.0, 0.0, 0.3333]
  proofs = []
  for _ in range(rng.randint(0, 5)):
    proofs.append([(rng.choice(names), rng.choice(args), rng.choice(probabilities)) for _ in range(rng.randint(1, 3))])
  return proofs


def Tkp(module, rng, cases, count):
  for _ in range(count):
    a, b = RandomProofs(rng), RandomProofs(rng)
    k = rng.choice([-1, 0, 1, 2, 3, 4])
    cases.append({'function': 'TkpProbConjunction', 'args': [a, b],
                  'result': Plain(module.TkpProbConjunction(Proofs(module, a), Proofs(module, b)))})
    cases.append({'function': 'TkpTop', 'args': [a + b, k],
                  'result': Plain(module.TkpTop(Proofs(module, a + b), k))})
    cases.append({'function': 'TkpProbability', 'args': [a],
                  'result': module.TkpProbability(Proofs(module, a))})


def MergeKv(module, rng, cases, count):
  keys = ['a', 'b', 'c', 'B', '\uff21', '\U0001f600']
  for _ in range(count):
    a = [(rng.choice(keys), float(rng.randint(-2, 5))) for _ in range(rng.randint(0, 4))]
    b = [(rng.choice(keys), float(rng.randint(-2, 5))) for _ in range(rng.randint(0, 4))]
    try:
      result = Plain(module.MergeKV(KeyValues(module, a), KeyValues(module, b)))
    except IndexError:
      continue  # the reference reads past the end of b; C++ is undefined there
    cases.append({'function': 'MergeKV', 'args': [a, b], 'result': result})


def main():
  ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
  ap.add_argument('--logica', default=r'D:\repos\logica', help='Logica checkout')
  ap.add_argument('--out', required=True, help='output directory')
  ap.add_argument('--count', type=int, default=300, help='random cases per function')
  ap.add_argument('--seed', type=int, default=20261214)
  args = ap.parse_args()

  sys.path.insert(0, os.path.join(args.logica, 'examples', 'extensions'))
  import timeline
  import tkp
  import mergekv

  os.makedirs(args.out, exist_ok=True)
  for name, module, make in [('timeline', timeline, Timeline), ('tkp', tkp, Tkp), ('mergekv', mergekv, MergeKv)]:
    rng = random.Random(args.seed)
    cases = []
    make(module, rng, cases, args.count)
    with open(os.path.join(args.out, name + '.json'), 'w', encoding='utf-8', newline='\n') as f:
      json.dump({'source': f'examples/extensions/{name}.py', 'seed': args.seed, 'cases': cases}, f, ensure_ascii=False, indent=0)
    print(f'{name}: {len(cases)} cases')


if __name__ == '__main__':
  main()
