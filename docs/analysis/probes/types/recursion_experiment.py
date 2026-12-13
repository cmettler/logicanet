"""Can recursive predicates be typed without unfolding recursion, with the reference's results?

  python -X utf8 -B recursion_experiment.py <file.l> [--mode native|duckdb] [-v]
  python -X utf8 -B recursion_experiment.py --corpus [--mode native|duckdb] [--out out/recursion_duckdb.json]

For one program it computes the signatures of the predicates

  REF     as the reference infers them: recursion unfolded into P_ROne / P_portal / P_diamond / P (diamond),
          P_ifrN (iterative), P_frN (horizontal), P_recursive_head / P_rN (vertical), then typed;
  RAW     infer.TypesInferenceEngine unchanged, on the program with recursion left whole (functors expanded,
          library appended): what the reference's algorithm does when nobody unfolds;
  SHARED  the same, but every predicate of a recursive component gets its signature cells before any rule is
          typed, and a call inside the component unifies with those cells instead of with a copy
          (one pass of destructive unification, monomorphic inside the component);
  PHASES  recursion left whole, each rule of a recursive component typed once per "instance" the reference
          would have created, against the signatures of the instances that instance reads (the schedule is
          written out in Schedule below; nothing is taken from functors.py or recursion_library.py except
          the decisions: style, depth, cover, order of a round, ignition).

and compares REF with each of the others on the predicates of the program as written. With PHASES it also
compares, name by name, every instance signature (P_ROne, P_diamond, ...) and the types of every expression
node of the instance's rules (as a multiset of rules).

Nothing is written into the reference checkout.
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

from parser_py import parse  # noqa: E402
from compiler import universe  # noqa: E402
from compiler import rule_translate  # noqa: E402
from compiler import functors  # noqa: E402
from compiler import neural_logica  # noqa: E402
from compiler import socratic_logica  # noqa: E402
from compiler.dialect_libraries import recursion_library  # noqa: E402
from type_inference.research import infer  # noqa: E402
from type_inference.research import reference_algebra  # noqa: E402
from type_inference.research import types_of_builtins  # noqa: E402

BUILTINS = set(types_of_builtins.TypesOfBultins())


class Skip(Exception):
  pass


# ---------------------------------------------------------------------------------------------------------
# The program with recursion left whole, and the reference's decisions about each component.

def WholeProgram(rules):
  """Returns (rules after functor expansion and library, decisions). Recursion is not unfolded."""
  decisions = []

  def Unfold(self, rules):
    annotations = universe.Annotations(rules, {})
    depth_map = annotations.annotations.get('@Recursive', {})
    rules = neural_logica.RewriteNeuralTargets(rules)
    self.InscribeOrbits(rules, depth_map)
    f = functors.Functors(rules)
    self.neural_components = neural_logica.ExtractNeuralComponents(f)
    default_mode, default_depth = ('diamond', 32) if annotations.Engine() == 'duckdb' else (None, 8)
    should_recurse, my_cover = f.RecursiveAnalysis(depth_map, default_mode, default_depth)
    for p, style in should_recurse.items():
      depth = depth_map.get(p, {}).get('1', default_depth)
      cover = set(my_cover[p])
      visible = {c for c in cover if '_MultBodyAggAux' not in c}
      reads = {c: [] for c in visible}
      for q, args in f.direct_args_of.items():
        if q in visible:
          for a in args:
            if a in cover:
              if a in visible:
                reads[q].append(a)
              else:
                reads[q].extend(a2 for a2 in f.direct_args_of[a] if a2 in cover)
      d = {'representative': p, 'style': style, 'depth': depth, 'cover': cover, 'visible': visible,
           'reads': {q: sorted(set(v) & cover) for q, v in reads.items()},
           'direct': {q: set(f.direct_args_of[q]) & cover for q in cover}}
      stop = f.GetStop(depth_map, p)
      d['socratic'] = any(depth_map.get(c, {}).get('mode') == 'socratic' for c in cover)
      d['neural'] = any(depth_map.get(c, {}).get('mode') == 'neural' for c in cover)
      if style == 'diamond':
        main = p if p in visible else min(visible)
        d['main'] = main
        d['order'] = recursion_library.DiamondOrder(visible, reads, main, stop)
        d['head_fields'] = {}
        for q in sorted(visible):
          head = next((r['head'] for r in f.rules if r['head']['predicate_name'] == q), None)
          if head is not None:
            d['head_fields'][q] = [fv['field'] for fv in head['record']['field_value']]
      elif style == 'iterative_horizontal':
        ignition = len(cover) + 3
        if ignition % 2 == depth % 2:
          ignition += 1
        d['ignition'] = depth_map.get(p, {}).get('ignition', ignition)
      decisions.append(d)
    return copy.deepcopy(f.rules)

  original_unfold = universe.LogicaProgram.UnfoldRecursion
  original_run = universe.LogicaProgram.RunTypechecker
  original_udfs = universe.LogicaProgram.BuildUdfs
  universe.LogicaProgram.UnfoldRecursion = Unfold
  universe.LogicaProgram.RunTypechecker = lambda self: ''
  universe.LogicaProgram.BuildUdfs = lambda self: None
  # The neural and socratic passes expect the unfolded machinery; they do not change what is typed.
  saved = {}
  for module, name, replacement in [
      (neural_logica, 'CheckNeuralPredicatesIterate', lambda annotations: None),
      (neural_logica, 'CompilePlans', lambda program: {}),
      (socratic_logica, 'CompilePlans', lambda program: {}),
      (neural_logica, 'CompleteFunctorIslands', lambda rules: None),
      (neural_logica, 'AppendAutoGrounds', lambda rules, functors: None),
      (neural_logica, 'ExtractColumnClasses', lambda rules: {})]:
    saved[module, name] = getattr(module, name)
    setattr(module, name, replacement)
  try:
    program = universe.LogicaProgram(copy.deepcopy(rules))
  finally:
    universe.LogicaProgram.UnfoldRecursion = original_unfold
    universe.LogicaProgram.RunTypechecker = original_run
    universe.LogicaProgram.BuildUdfs = original_udfs
    for (module, name), value in saved.items():
      setattr(module, name, value)
  return [r for _, r in program.rules], decisions


# ---------------------------------------------------------------------------------------------------------
# Dependency order of the whole program.

def Mentions(rule):
  names = []
  def Act(node):
    if 'predicate_name' in node:
      names.append(node['predicate_name'])
  infer.Walk(rule, Act)
  names.remove(rule['head']['predicate_name'])  # the head itself is not a mention
  return names


def Components(rules):
  """Strongly connected components of the defined predicates, callees first (Tarjan, iterative)."""
  graph = collections.OrderedDict()
  for r in rules:
    p = r['head']['predicate_name']
    graph.setdefault(p, [])
    for n in Mentions(r):
      if n != p or True:
        graph[p].append(n)
  for p in graph:
    graph[p] = [n for n in dict.fromkeys(graph[p]) if n in graph]
  index = {}
  low = {}
  on_stack = set()
  stack = []
  result = []
  counter = [0]
  for root in graph:
    if root in index:
      continue
    work = [(root, iter(graph[root]))]
    index[root] = low[root] = counter[0]
    counter[0] += 1
    stack.append(root)
    on_stack.add(root)
    while work:
      node, it = work[-1]
      advanced = False
      for n in it:
        if n not in index:
          index[n] = low[n] = counter[0]
          counter[0] += 1
          stack.append(n)
          on_stack.add(n)
          work.append((n, iter(graph[n])))
          advanced = True
          break
        elif n in on_stack:
          low[node] = min(low[node], index[n])
      if advanced:
        continue
      work.pop()
      if work:
        low[work[-1][0]] = min(low[work[-1][0]], low[node])
      if low[node] == index[node]:
        component = []
        while True:
          n = stack.pop()
          on_stack.discard(n)
          component.append(n)
          if n == node:
            break
        recursive = len(component) > 1 or node in graph[node]
        result.append((component, recursive))
  return result


# ---------------------------------------------------------------------------------------------------------
# Typing instances.

class Typer:
  """Types rules against a table of signatures, the way TypesInferenceEngine.InferTypes does for one rule."""

  def __init__(self, rules):
    self.signatures = types_of_builtins.TypesOfBultins()
    self.rules_of = collections.OrderedDict()
    for r in rules:
      self.rules_of.setdefault(r['head']['predicate_name'], []).append(r)
    self.typed = collections.OrderedDict()  # instance name -> typed copies of its rules
    self.shared = set()  # names whose calls unify with the signature's own cells (SHARED variant)
    self._engine = infer.TypesInferenceEngine([], 'duckdb')
    self._engine.predicate_signature = self.signatures

  def TypeInstance(self, predicate, name, rename):
    """Types the rules of `predicate` as instance `name`; `rename` maps a mentioned name to the instance it
    reads, or to None for 'no signature' (nil, an _RZero nobody bound)."""
    for rule in self.rules_of[predicate]:
      r = copy.deepcopy(rule)
      def Act(node):
        if 'predicate_name' in node and node['predicate_name'] in rename:
          target = rename[node['predicate_name']]
          node['predicate_name'] = target if target is not None else 'nil'
      infer.Walk(r, Act)
      r['head']['predicate_name'] = name
      if name[0] == '@':
        continue
      self.Infer(r)
      self._engine.UpdateTypes(r)
      self.typed.setdefault(name, []).append(r)

  def Infer(self, rule):
    t = infer.TypeInferenceForRule(rule, self.signatures)
    if not self.shared:
      t.PerformInference()
      return
    # SHARED: calls of the component's predicates see the signature's own cells.
    t.InitTypes()
    t.MindPodLiterals()
    original = reference_algebra.TypeStructureCopier
    shared_cells = set()
    for name in self.shared:
      for cell in self.signatures.get(name, {}).values():
        shared_cells.add(id(cell))
    class Copier(original):
      def CopyTypeReference(self, t):
        if id(t) in shared_cells:
          return t
        return original.CopyTypeReference(self, t)
    reference_algebra.TypeStructureCopier = Copier
    # The head is unified with the signature by UpdateTypes; the reference's extra unification of a later
    # rule's head with a copy fails on aggregated heads (KeyError 'expression'), so it is left out here.
    head_name = rule['head']['predicate_name']
    if head_name in self.shared:
      rule['head']['predicate_name'] = 'nil'
    try:
      t.MindBuiltinFieldTypes()
    finally:
      reference_algebra.TypeStructureCopier = original
      rule['head']['predicate_name'] = head_name
    t.IterateInference()

  def Finish(self):
    for rules in self.typed.values():
      for r in rules:
        infer.Walk(r, infer.ConcretizeTypes)


def Schedule(typer, d):
  """Types one recursive component the way the unfolded program is typed. d is a decision of WholeProgram."""
  style, cover, visible = d['style'], d['cover'], d['visible']
  helpers = cover - visible
  T = typer.TypeInstance

  def Flat(p, name, env, tag):
    # Helpers (P_MultBodyAggAux) that p reads are copied with it: P_MultBodyAggAux_fN in the reference.
    rename = dict(env)
    for h in sorted(d['direct'][p] & helpers):
      T(h, '%s@%s' % (h, tag), env)
      rename[h] = '%s@%s' % (h, tag)
    T(p, name, rename)

  if d.get('socratic'):
    raise Skip('socratic')  # the final P is a copy rule P(...) :- P_diamond(...), out of scope
  if style == 'diamond':
    order = d['order']
    position = {p: i for i, p in enumerate(order)}
    unknown = {c: None for c in visible}
    # The templates: helpers under their own names, P as P_ROne, reading P_RZero (which nobody defines).
    for h in sorted(helpers):
      T(h, h, unknown)
    for p in sorted(visible):
      T(p, p + '_ROne', unknown)
    # P_portal(f: TypeRepr("P", "f"), ...) :- 1 = 0: every column unconstrained until TypeRepr is resolved.
    for p in order:
      if p in d['head_fields']:
        typer.signatures[p + '_portal'] = {
            f: reference_algebra.TypeReference('Any') for f in d['head_fields'][p]}
    for p in order:
      Flat(p, p + '_diamond', {a: a + '_portal' for a in d['reads'][p]}, p + '_diamond')
    for p in order:
      Flat(p, p, {a: (a if position[a] < position[p] else a + '_diamond') for a in d['reads'][p]}, p)
    # TypeRepr: the portal's columns become copies of P's.
    for p in order:
      if p in d['head_fields']:
        for f, cell in typer.signatures[p + '_portal'].items():
          if f in typer.signatures[p]:
            reference_algebra.Unify(
                cell, reference_algebra.TypeStructureCopier().CopyConcreteOrReferenceType(
                    typer.signatures[p][f]))
    return

  if style in ('horizontal', 'iterative_horizontal'):
    suffix, levels = ('_fr', d['depth'] + 1) if style == 'horizontal' else ('_ifr', d['ignition'])
    unknown = {c: None for c in visible}
    for h in sorted(helpers):
      T(h, h, unknown)
    for p in sorted(visible):
      T(p, p + '_ROne', unknown)
    for i in range(levels):
      for p in sorted(visible):
        name = '%s%s%d' % (p, suffix, i)
        env = {a: (None if i == 0 else '%s%s%d' % (a, suffix, i - 1)) for a in d['reads'][p]}
        Flat(p, name, env, name)
    last = levels - 1
    for p in sorted(visible):
      # P := P_ifr<last>() copies P_ifr<last>'s rules: they read level last - 1.
      Flat(p, p, {a: (None if last == 0 else '%s%s%d' % (a, suffix, last - 1)) for a in d['reads'][p]}, p)
    return

  if style == 'vertical':
    main = d['representative']
    members = sorted(cover - {main})
    depth = d['depth']
    def Members(tag, recursive):
      # c_recursive_head copies, callees first (the members are acyclic once main is cut).
      done = {}
      def Make(c):
        if c in done:
          return done[c]
        rename = {main: recursive}
        for c2 in sorted(d['direct'][c] - {main, c}):
          rename[c2] = Make(c2)
        name = '%s_recursive_head@%s' % (c, tag)
        T(c, name, rename)
        done[c] = name
        return name
      for c in members:
        Make(c)
      return done
    # Templates.
    template = {main: None}
    names = {}
    def Template(c):
      if c in names:
        return names[c]
      rename = {main: None}
      for c2 in sorted(d['direct'][c] - {main, c}):
        rename[c2] = Template(c2)
      names[c] = c + '_recursive_head'
      T(c, names[c], rename)
      return names[c]
    for c in members:
      Template(c)
    rename = {main: None}
    rename.update({c: names[c] for c in members if c in d['direct'][main]})
    T(main, main + '_recursive_head', rename)
    previous = None
    for i in range(depth + 1):
      copies = Members('r%d' % i, previous)
      rename = {main: previous}
      rename.update({c: copies[c] for c in members if c in d['direct'][main]})
      T(main, '%s_r%d' % (main, i), rename)
      if i < depth:
        previous = '%s_r%d' % (main, i)
    # P := P_r<depth>() copies only P_r<depth>'s own rules: they read what P_r<depth> reads.
    copies = Members('final', previous)
    rename = {main: previous}
    rename.update({c: copies[c] for c in members if c in d['direct'][main]})
    T(main, main, rename)
    # c := c_recursive_head(P_recursive: P).
    for c in members:
      copies = {}
      def Make(c2, top):
        rename = {main: main}
        for c3 in sorted(d['direct'][c2] - {main, c2}):
          if c3 not in copies:
            copies[c3] = '%s_recursive_head@%s' % (c3, c)
            Make(c3, False)
          rename[c3] = copies[c3]
        T(c2, c if top else copies[c2], rename)
      Make(c, True)
    return

  raise Skip('style ' + style)


def CopiedDecision(component, decisions):
  """A component that a functor copied (X_fN for every member X) is typed as its origin is."""
  suffixes = {re.search(r'_f\d+$', c).group(0) if re.search(r'_f\d+$', c) else None for c in component}
  if len(suffixes) != 1 or None in suffixes:
    raise Skip('component %s is not one of the reference\'s' % sorted(component))
  [suffix] = suffixes
  origin = {c[:-len(suffix)] for c in component}
  for d in decisions:
    if d['cover'] == origin:
      R = lambda x: x + suffix
      copy_ = dict(d)
      copy_['copied'] = True
      copy_['representative'] = R(d['representative'])
      copy_['cover'] = {R(c) for c in d['cover']}
      copy_['visible'] = {R(c) for c in d['visible']}
      copy_['reads'] = {R(q): [R(a) for a in v] for q, v in d['reads'].items()}
      copy_['direct'] = {R(q): {R(a) for a in v} for q, v in d['direct'].items()}
      if 'order' in d:
        copy_['order'] = [R(c) for c in d['order']]
        copy_['main'] = R(d['main'])
        copy_['head_fields'] = {R(q): v for q, v in d['head_fields'].items()}
      return copy_
  raise Skip('component %s is not one of the reference\'s' % sorted(component))


def Phases(rules, decisions):
  typer = Typer(rules)
  by_member = {}
  for d in decisions:
    for c in d['cover']:
      by_member[c] = d
  done = set()
  for component, recursive in Components(rules):
    if recursive:
      d = by_member.get(component[0])
      if d is None:
        d = CopiedDecision(component, decisions)
        for c in d['cover']:
          by_member[c] = d
      if set(component) != d['cover']:
        raise Skip('component %s is not one of the reference\'s' % sorted(component))
      if not d['depth']:
        raise Skip('depth 0')
      if id(d) not in done:
        done.add(id(d))
        Schedule(typer, d)
    else:
      [p] = component
      typer.TypeInstance(p, p, {})
  typer.Finish()
  return typer


def Whole(rules, decisions, shared):
  """RAW or SHARED: one pass over the whole program in the reference's order (complexity)."""
  rules = copy.deepcopy(rules)
  engine = infer.TypesInferenceEngine(rules, 'duckdb')
  if not shared:
    engine.InferTypes()
    return engine.predicate_signature, engine.parsed_rules
  typer = Typer([])
  typer.signatures = engine.predicate_signature
  typer._engine = engine
  for d in decisions:
    for c in d['cover']:
      typer.shared.add(c)
  # Signature cells exist before the first rule is typed: fields of the first rule in inference order.
  for rule in engine.parsed_rules:
    name = rule['head']['predicate_name']
    if name in typer.shared and name not in engine.predicate_signature:
      engine.predicate_signature[name] = {
          fv['field']: reference_algebra.TypeReference('Any') for fv in rule['head']['record']['field_value']}
  for rule in engine.parsed_rules:
    if rule['head']['predicate_name'][0] == '@':
      continue
    typer.Infer(rule)
    engine.UpdateTypes(rule)
  for rule in engine.parsed_rules:
    infer.Walk(rule, infer.ConcretizeTypes)
  return engine.predicate_signature, engine.parsed_rules


# ---------------------------------------------------------------------------------------------------------
# Comparing.

def SignatureText(signature):
  return ', '.join('%s: %s' % (k, D.TypeText(v)) for k, v in signature.items())


def Skeleton(rule):
  """The types of a rule's expression nodes in walk order, without predicate names."""
  result = []
  def Act(node):
    if 'type' in node:
      result.append('%s :: %s' % (node.get('expression_heritage', '?'), D.TypeText(node['type']['the_type'])))
  infer.Walk(rule, Act)
  return '\n'.join(result)


def HasBad(rules):
  found = []
  def Act(node):
    if 'type' in node and isinstance(reference_algebra.VeryConcreteType(node['type']['the_type']),
                                     reference_algebra.BadType):
      found.append(1)
  for r in rules:
    infer.Walk(r, Act)
  return bool(found)


def Experiment(text, mode='native', verbose=False):
  result = {}
  parse.TOO_MUCH = 'too much'
  rules = parse.ParseFile(text)['rule']
  if mode == 'duckdb':
    rules = C.ForceDuckDb(rules)
  written = [r['head']['predicate_name'] for r in rules if r['head']['predicate_name'][0] != '@']
  # REF
  try:
    program = universe.LogicaProgram(copy.deepcopy(rules))
    if not program.typing_engine:
      result['ref'] = 'untyped'
      return result
    ref_signatures = program.predicate_signatures
    ref_rules = collections.OrderedDict()
    for name, rule in program.rules:
      ref_rules.setdefault(name, []).append(rule)
    result['ref'] = 'typed'
  except infer.TypeErrorCaughtException as e:
    result['ref'] = 'type_error'
    result['ref_message'] = D.Clean(e)
    ref_signatures = None
  except (rule_translate.RuleCompileException, functors.FunctorError) as e:
    result['ref'] = 'error'
    return result
  except Exception as e:  # pylint: disable=broad-except
    result['ref'] = 'crash: %s' % type(e).__name__
    return result
  try:
    whole, decisions = WholeProgram(rules)
  except Exception as e:  # pylint: disable=broad-except
    result['whole'] = 'failed: %s: %s' % (type(e).__name__, D.Clean(e)[:100])
    return result
  result['components'] = [
      {'style': d['style'], 'depth': d['depth'], 'cover': sorted(d['cover']),
       'order': d.get('order'), 'ignition': d.get('ignition')} for d in decisions]
  if not decisions:
    result['recursive'] = False
  else:
    result['recursive'] = True
  for r in rules:
    if r['head']['predicate_name'] == '@Make':
      e = r['head']['record']['field_value'][0]['value']['expression']
      written.append(e['literal']['the_predicate']['predicate_name'])
  written = [p for p in dict.fromkeys(written)]

  def Compare(label, signatures, error):
    entry = {}
    if error:
      entry['error'] = error
    if ref_signatures is None:
      entry['verdict'] = ('both fail' if error else 'REF fails, %s does not' % label)
    elif error:
      entry['verdict'] = '%s fails, REF does not' % label
    else:
      different = {}
      for p in written:
        a = SignatureText(ref_signatures[p]) if p in ref_signatures else None
        b = SignatureText(signatures[p]) if p in signatures else None
        if a != b:
          different[p] = {'ref': a, label: b}
      entry['different'] = different
      entry['verdict'] = 'same' if not different else 'different'
    result[label] = entry
    return entry

  for label, shared in [('raw', False), ('shared', True)]:
    try:
      signatures, typed = Whole(whole, decisions, shared)
      error = 'bad type' if HasBad(typed) else None
      Compare(label, signatures, error)
    except infer.TypeErrorCaughtException as e:
      Compare(label, None, D.Clean(e))
    except Exception as e:  # pylint: disable=broad-except
      Compare(label, None, 'crash %s: %s' % (type(e).__name__, D.Clean(e)[:200]))

  try:
    typer = Phases(whole, decisions)
    bad = any(HasBad(rs) for rs in typer.typed.values())
    entry = Compare('phases', typer.signatures, 'bad type' if bad else None)
    if ref_signatures is not None and not bad:
      # Every instance the reference also has, by name: signature and the types of every node.
      instance_differences = {}
      nodes_differences = {}
      compared = 0
      for name, typed in typer.typed.items():
        if '@' in name or name not in ref_rules:
          continue
        compared += 1
        a = SignatureText(ref_signatures[name])
        b = SignatureText(typer.signatures[name])
        if a != b:
          instance_differences[name] = {'ref': a, 'phases': b}
        sa = sorted(Skeleton(r) for r in ref_rules[name])
        sb = sorted(Skeleton(r) for r in typed)
        if sa != sb:
          nodes_differences[name] = {'ref': sa, 'phases': sb}
      missing = [n for n in ref_rules if n not in typer.typed and n[0] != '@' and
                 not re.search(r'_f\d+$|_portal$|_before$|_fixpoint$|^Nullified|^LogicaCompilerConstant', n)]
      entry['instances_compared'] = compared
      entry['instance_differences'] = instance_differences
      entry['node_differences'] = nodes_differences
      entry['ref_only'] = missing
      if instance_differences or nodes_differences:
        entry['verdict'] = 'different'
  except Skip as e:
    result['phases'] = {'verdict': 'skipped: %s' % e}
  except infer.TypeErrorCaughtException as e:
    Compare('phases', None, D.Clean(e))
  except Exception as e:  # pylint: disable=broad-except
    import traceback
    Compare('phases', None, 'crash %s: %s' % (type(e).__name__, D.Clean(e)[:200]))
    if verbose:
      traceback.print_exc()
  return result


def Show(result):
  print(json.dumps(result, indent=1, default=str))


def main():
  ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
  ap.add_argument('file', nargs='?')
  ap.add_argument('--corpus', action='store_true')
  ap.add_argument('--mode', default='native', choices=['native', 'duckdb'])
  ap.add_argument('--out')
  ap.add_argument('--only')
  ap.add_argument('-v', action='store_true')
  args = ap.parse_args()
  if args.out:
    args.out = os.path.abspath(args.out)
  if not args.corpus:
    with open(args.file, encoding='utf-8') as f:
      text = f.read()
    os.chdir(D.LOGICA)
    Show(Experiment(text, args.mode, verbose=args.v))
    return
  os.chdir(D.LOGICA)
  results = {}
  tally = collections.Counter()
  for corpus, rel, path in C.Programs():
    if args.only and not re.search(args.only, rel):
      continue
    with open(path, encoding='utf-8') as f:
      text = f.read()
    try:
      r = Experiment(text, args.mode)
    except Exception as e:  # pylint: disable=broad-except
      r = {'ref': 'experiment crashed: %s: %s' % (type(e).__name__, D.Clean(e)[:200])}
    results['%s/%s' % (corpus, rel)] = r
    line = [r.get('ref')]
    if 'raw' in r:
      recursive = 'recursive' if r.get('recursive') else 'plain'
      for label in ['raw', 'shared', 'phases']:
        verdict = r.get(label, {}).get('verdict', '-')
        tally[(recursive, label, verdict)] += 1
        line.append('%s=%s' % (label, verdict))
      line.append(recursive)
    else:
      tally[('-', 'ref', str(r.get('ref')) + ' ' + str(r.get('whole', '')))] += 1
    print('%s/%s: %s' % (corpus, rel, ' '.join(str(x) for x in line)), flush=True)
  print()
  for key, n in sorted(tally.items()):
    print('%5d  %s' % (n, ' | '.join(key)))
  if args.out:
    with open(args.out, 'w', encoding='utf-8', newline='\n') as f:
      json.dump(results, f, indent=1, default=str)


if __name__ == '__main__':
  main()
