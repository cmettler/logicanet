"""Prototype oracle for rung 6: what the reference decides at the predicate level and what plan it hands the runtime.

For every program of both corpora that parses, typed as a DuckDB program (every @Engine rewritten to "duckdb", as
tools/reference/dump_types.py and dump_cq.py do), builds LogicaProgram and writes <out>/<corpus>/<path>.json:

  "outcome", "message"   as dump_types.py (typed | untyped | type_error | compile_error | functor_error | crash)
  "setup"                the statements of Annotations.Preamble() (schema, sequence, threads, LOAD, ATTACH); the record
                         type definitions are in the types dump
  "predicates"           one entry per predicate that has rules (the library's only when the program redefines it):
       {"ref", "rules": n, "distinct": bool, "injectable": bool, "placement": "cte" | "inline" | "table",
        "table": {"name", "overwrite", "copy"} (placement table), "order_by": [...], "limit": n}
       injectable: exactly one rule, not distinct, OkInjection (universe.py:1209-1211, 260-267): such a predicate is
       never a node of its own when read; the placement says what it is when it is read as a table nevertheless
       (it never is) or compiled as a goal.
  "external"             [{"ref", "table"}] names that are read but have no rules, with @Ground if any
  "loops"                every @Iteration of the program: {"ref", "steps": [ref, ...] in round order,
                         "repetitions", "stop": the steps whose relation is the stop signal | null,
                         "cadence", "mode", "style": diamond | iterative | user}
  "goals"                for every predicate of the program's own text (and every @Make'd name), compiled as the goal
                         with FormattedPredicateSql and turned into a plan with concertina_lib.BuildConcertina:
       {"goal", "outcome": "ok" | "error", "type", "message",
        "statements": [{"ref", "kind": "goal" | "table" | "external",
                        "requires": [ref, ...] sorted,
                        "ctes": [ref, ...]          the WITH list of the statement, dependencies first,
                        "table": ..., "copy": ...}] sorted by ref,
        "order": [ref, ...]                         Concertina.SortActions: the order of first execution,
        "loops": [ref, ...]                         the loops whose steps are in the plan,
        "reads": {ref: [[ref, how], ...]}           for every predicate compiled (statement, CTE or inline): the
                                                    tables its rules read after injection, in first-read order;
                                                    how = table | cte | inline | external,
        "nil": {ref: k}                             rules left out of a union because they read nil,
        "closure": [ref, ...]}                      statements the goal does not require: steps of a loop compiled
                                                    only by PerformIterationClosure, and what only they read

Names. No machinery name of the unfolding is written; `ref` is:
    P                      a predicate of the program (also the final of a recursive member, as rung 5's RelationRef.Key)
    Init(P)                P_portal as a statement (the empty, typed state)
    Step(P)                P_diamond as a statement
    State(P)               P_portal / P_diamond when READ, and the table both write
    Level(P,i)             P_ifr<i>, P_fr<i>, P_r<i>
    Before(P), Converged(P)   P_before, P_fixpoint (the reference's fixpoint detection)
    Helper(H,phase)        a copy of a multi-body aggregation helper read in that phase (H_fN)
    Template(P)            P_ROne, P_recursive_head (never compiled in a real run)
    ...#fN                 the same inside a functor copy of the recursion (CompleteFunctorIslands' family)
A stop file name (it holds the time of day) is written "stop".

Run from the repository root with Python 3.12 after tools/reference/dump_parse.py (it imports dump_model.py and
dump_types.py); the output goes to artifacts/reference/ra (docs/analysis/10-relational-algebra.md §7):

    python -X utf8 -B tools/reference/dump_ra.py

Nothing is executed on a database and nothing is written outside --out.
"""

import argparse
import collections
import copy
import json
import os
import re
import subprocess
import sys
import time
import types

HERE = os.path.dirname(os.path.abspath(__file__))


ANSI = re.compile(r'\x1b\[[0-9;]*m')
STOP_FILE = re.compile(r'/tmp/logical_stop_\d+_[^\'"]*')
HELPER = '_MultBodyAggAux'


def Clean(text):
  return ANSI.sub('', str(text))


def main():
  ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
  ap.add_argument('--logica', default=r'D:\repos\logica')
  ap.add_argument('--out', default='artifacts/reference/ra')
  ap.add_argument('--corpora', default='artifacts/reference', help='where dump_parse.py wrote its manifests')
  ap.add_argument('--tools', default=HERE, help='dump_model.py, dump_types.py')
  ap.add_argument('--only')
  ap.add_argument('--goals', default='own', help='own: every predicate of the program text; Test: only Test')
  args = ap.parse_args()
  if sys.flags.utf8_mode != 1:
    sys.exit('Run with -X utf8.')
  root = os.path.abspath(args.logica)
  out = os.path.abspath(args.out)
  corpora = os.path.abspath(args.corpora)
  os.environ.pop('LOGICA_PARSER', None)
  sys.dont_write_bytecode = True
  sys.modules.setdefault('readline', types.ModuleType('readline'))
  sys.path.insert(0, root)
  sys.path.insert(0, os.path.abspath(args.tools))
  # pylint: disable=import-outside-toplevel
  from parser_py import parse
  from compiler import dialects
  from compiler import universe
  from compiler import functors
  from compiler import rule_translate
  from compiler.dialect_libraries import recursion_library
  from type_inference.research import infer
  from common import concertina_lib
  import dump_model
  import dump_types

  library_text = dialects.Get('duckdb').LibraryProgram()
  original_parse = parse.ParseFile
  cache = {}

  def ParseFile(s, *a, **k):
    if s is library_text and not a and not k:
      if 'lib' not in cache:
        cache['lib'] = original_parse(s)
      return copy.deepcopy(cache['lib'])
    return original_parse(s, *a, **k)
  parse.ParseFile = ParseFile
  library_names = []
  for r in original_parse(library_text)['rule']:
    if r['head']['predicate_name'] not in library_names:
      library_names.append(r['head']['predicate_name'])

  # ---- instrumentation: what is read from where, while FormattedPredicateSql runs ------------------------------
  state = {'active': False, 'stack': [], 'reads': None, 'nil': None, 'closure': None, 'nil_frames': []}
  saved_tt = universe.SubqueryTranslator.TranslateTable
  saved_ps = universe.LogicaProgram.PredicateSql
  saved_srs = universe.LogicaProgram.SingleRuleSql

  def How(program, table):
    if table in program.table_aliases:
      return 'alias'
    if program.annotations.Ground(table):
      return 'table'
    if table in program.defined_predicates:
      return 'cte' if program.execution.With(table) else 'inline'
    return 'external'

  def TranslateTable(self, table, external_vocabulary, edge_needed=True):
    if state['active']:
      how = How(self.program, table)
      if state['stack']:
        reads = state['reads'].setdefault(state['stack'][-1], [])
        if [table, how] not in reads:
          reads.append([table, how])
      elif table not in state['closure']:
        state['closure'].append(table)
    return saved_tt(self, table, external_vocabulary, edge_needed)

  def PredicateSql(self, name, allocator=None, external_vocabulary=None):
    if not state['active']:
      return saved_ps(self, name, allocator, external_vocabulary)
    state['stack'].append(name)
    state['nil_frames'].append([0])
    state['reads'].setdefault(name, [])
    try:
      return saved_ps(self, name, allocator, external_vocabulary)
    finally:
      state['stack'].pop()
      k = state['nil_frames'].pop()[0]
      if k:
        state['nil'][name] = k

  def SingleRuleSql(self, rule, allocator=None, external_vocabulary=None, is_combine=False, must_not_be_nil=False):
    sql = saved_srs(self, rule, allocator, external_vocabulary, is_combine, must_not_be_nil)
    if state['active'] and not is_combine and state['nil_frames'] and sql.startswith('/* nil */'):
      state['nil_frames'][-1][0] += 1
    return sql

  universe.SubqueryTranslator.TranslateTable = TranslateTable
  universe.LogicaProgram.PredicateSql = PredicateSql
  universe.LogicaProgram.SingleRuleSql = SingleRuleSql

  class Dry(object):
    def Run(self, action):
      pass

    def RunPlan(self, *a, **k):
      return {}

  # ---- names ---------------------------------------------------------------------------------------------------
  def Namer(program, rules):
    """Returns (NodeRef, ReadRef, components)."""
    try:
      components = dump_model.Recursion(rules, universe, functors, recursion_library)[3]
    except Exception:  # pylint: disable=broad-except
      components = []
    unfolded = [c for c in components if c['unfolded']]
    members = set()
    for c in unfolded:
      members |= set(c['members'])
    names = set()

    def Collect(node):
      if 'predicate_name' in node:
        names.add(node['predicate_name'])
    for _, rule in program.rules:
      infer.Walk(rule, Collect)
    origin = dump_types.OriginMap(unfolded, names) if unfolded else {}
    # A helper's copy takes the phase of the rule that reads it (as dump_cq.py).
    copy_phase = {}
    for head, rule in program.rules:
      phase = origin.get(head, (None, 'final' if head in members else None))[1]

      def Readers(node, phase=phase):
        if 'predicate_name' in node and origin.get(node['predicate_name'], ('', ''))[1].startswith('copy'):
          if phase and not phase.startswith('copy'):
            copy_phase[node['predicate_name']] = phase
      infer.Walk(rule, Readers)

    def Classify(name):
      """(kind, member, extra) for a machinery name, else None."""
      if name in origin:
        who, phase = origin[name]
        phase = copy_phase.get(name, phase)
        if HELPER in who and not name.endswith(('_ROne', '_recursive_head')):
          return ('helper', who, phase)
        if phase == 'portal':
          return ('init', who, None)
        if phase == 'step':
          return ('step', who, None)
        if phase.startswith('level'):
          return ('level', who, int(phase[5:]))
        if phase == 'template':
          return ('template', who, None)
        if phase.startswith('copy'):
          return ('copy', who, phase)
        return None
      for suffix, kind in [('_before', 'before'), ('_fixpoint', 'converged')]:
        if name.endswith(suffix) and name[:-len(suffix)] in members:
          return (kind, name[:-len(suffix)], None)
      return None

    def Split(name):
      """Strips Nullified and the family of a functor copy of a recursion: (base name, family, nullified)."""
      nullified = name.startswith('Nullified')
      if nullified:
        name = name[len('Nullified'):]
      family = ''
      if Classify(name) is None and name not in members:
        m = re.match(r'^(.*?)((?:_f\d+)+)$', name)
        if m and (Classify(m.group(1)) is not None or m.group(1) in members):
          name, family = m.group(1), '#' + m.group(2)[1:].replace('_', '')
      return name, family, nullified

    def Ref(name, read):
      base, family, nullified = Split(name)
      c = Classify(base)
      if c is None:
        r = base
      else:
        kind, who, extra = c
        r = {'init': 'State(%s)' if read else 'Init(%s)',
             'step': 'State(%s)' if read else 'Step(%s)',
             'level': 'Level(%s,' + str(extra) + ')',
             'template': 'Template(%s)',
             'before': 'Before(%s)',
             'converged': 'Converged(%s)',
             'helper': 'Helper(%s,' + str(extra) + ')',
             'copy': '%s@' + str(extra)}[kind] % who
      return ('Nullified:' if nullified else '') + r + family

    return (lambda n: Ref(n, False)), (lambda n: Ref(n, True)), unfolded

  def TableRef(program, name, node_ref, read_ref):
    """The table a grounded predicate writes: the reference names it <dataset>.<predicate>."""
    ground = program.annotations.Ground(name)
    if not ground:
      return None
    dataset = program.annotations.Dataset()
    table = ground.table_name
    if isinstance(table, str) and table.startswith(dataset + '.') and table[len(dataset) + 1:] in program.defined_predicates | {name}:
      owner = table[len(dataset) + 1:]
      table = {'of': read_ref(owner)}
    copy_to = ground.copy_to_file
    if copy_to and STOP_FILE.search(copy_to):
      copy_to = 'stop'
    return {'name': table, 'overwrite': ground.overwrite, 'copy': copy_to}

  def Loops(program, node_ref):
    result = []
    try:
      iterations = program.annotations.Iterations()
    except Exception as e:  # pylint: disable=broad-except
      return [{'error': Clean(e)[:300]}]
    for name, it in iterations.items():
      stop = []
      for p in it['predicates']:
        g = program.annotations.annotations['@Ground'].get(p, {})
        if it.get('stop_signal') and g.get('copy_to_file') == it.get('stop_signal'):
          stop.append(node_ref(p))
      style = ('diamond' if name.endswith('_diamond_iter') or re.search(r'_diamond_iter(_f\d+)+$', name) else
               'iterative' if any(re.search(r'_ifr\d+(_f\d+)*$', p) for p in it['predicates']) else 'user')
      main = re.sub(r'_diamond_iter((?:_f\d+)*)$', lambda m: m.group(1).replace('_f', '#f'), name)
      result.append(collections.OrderedDict([
          ('ref', 'Loop(%s)' % main), ('style', style),
          ('steps', [node_ref(p) for p in it['predicates']]),
          ('repetitions', it['repetitions']),
          ('stop', stop if it.get('stop_signal') else None),   # the steps that write the stop relation
          ('cadence', it.get('stop_cadence')), ('mode', it.get('mode')),
          ('python_plan', name in getattr(program, 'neural_plans', {}))]))
    return result

  def Goal(program, goal, node_ref, read_ref, loop_refs):
    state.update(active=True, stack=[], reads=collections.OrderedDict(), nil={}, closure=[], nil_frames=[])
    try:
      program.FormattedPredicateSql(goal)
    except RecursionError:
      return {'goal': goal, 'outcome': 'error', 'type': 'crash:RecursionError', 'message': ''}
    except Exception as e:  # pylint: disable=broad-except
      kind = ('type_error' if isinstance(e, infer.TypeErrorCaughtException) else
              'compile_error' if isinstance(e, rule_translate.RuleCompileException) else
              'assertion' if isinstance(e, AssertionError) else 'crash:' + type(e).__name__)
      return {'goal': goal, 'outcome': 'error', 'type': kind, 'message': Clean(e)[:600]}
    finally:
      state['active'] = False
    execution = program.execution
    config, _, iterations, _ = concertina_lib.BuildConcertina([execution], 'duckdb')
    statements = []
    for node in config:
      name = node['name']
      entry = collections.OrderedDict()
      entry['ref'] = node_ref(name)
      entry['kind'] = {'final': 'goal', 'intermediate': 'table', 'data': 'external'}[node['type']]
      entry['requires'] = sorted(node_ref(r) for r in node['requires'])
      if node['type'] != 'data':
        entry['ctes'] = [read_ref(d) for d in execution.table_to_with_dependencies.get(name, [])]
      if node['type'] == 'intermediate':
        t = TableRef(program, name, node_ref, read_ref)
        if t:
          entry['table'] = t['name']
          entry['overwrite'] = t['overwrite']
          entry['copy'] = t['copy']
      statements.append(entry)
    statements.sort(key=lambda e: e['ref'])
    try:
      c = concertina_lib.Concertina(config, Dry(), display_mode='silent', iterations=iterations)
      order = [node_ref(a) for a in c.actions_to_run]
    except AssertionError as e:
      order = {'error': Clean(e)[:200]}
    present = {n['name'] for n in config}
    loops = [loop_refs[name] for name, it in iterations.items()
             if name in loop_refs and any(p in present for p in it['predicates'])]
    reads = collections.OrderedDict()
    for reader, tables in state['reads'].items():
      key = node_ref(reader) if reader in present else read_ref(reader)
      merged = reads.setdefault(key, [])
      for table, how in tables:
        item = [read_ref(table), how]
        if item not in merged:
          merged.append(item)
    result = collections.OrderedDict([
        ('goal', goal), ('outcome', 'ok'), ('statements', statements), ('order', order), ('loops', loops),
        ('reads', collections.OrderedDict(sorted(reads.items())))])
    if state['nil']:
      result['nil'] = dict(sorted(((node_ref(k) if k in present else read_ref(k)), v)
                                  for k, v in state['nil'].items()))
    # What the goal does not need: statements not reachable from it through `requires`. They are in the plan only
    # because PerformIterationClosure compiles every step of a loop one of whose steps is needed.
    by_ref = {e['ref']: e for e in statements}
    reached, todo = set(), [node_ref(goal)]
    while todo:
      r = todo.pop()
      if r in reached or r not in by_ref:
        continue
      reached.add(r)
      todo.extend(by_ref[r]['requires'])
    closure = sorted(r for r in by_ref if r not in reached)
    if closure:
      result['closure'] = closure
    return result

  def One(rules):
    rules = dump_types.ForceDuckDb(rules)
    own = []
    for r in rules:
      head = r['head']['predicate_name']
      if head == '@Make':
        try:
          head = r['head']['record']['field_value'][0]['value']['expression']['literal']['the_predicate'][
              'predicate_name']
        except (KeyError, IndexError, TypeError):
          continue
      if head[0] != '@' and head not in own:
        own.append(head)
    try:
      program = universe.LogicaProgram(copy.deepcopy(rules))
    except infer.TypeErrorCaughtException as e:
      return {'outcome': 'type_error', 'message': Clean(e)}
    except rule_translate.RuleCompileException as e:
      return {'outcome': 'compile_error', 'message': Clean(e)}
    except functors.FunctorError as e:
      return {'outcome': 'functor_error', 'message': Clean(e)}
    except SystemExit:
      return {'outcome': 'crash', 'message': 'SystemExit'}
    except RecursionError:
      return {'outcome': 'crash', 'message': 'RecursionError'}
    except Exception as e:  # pylint: disable=broad-except
      return {'outcome': 'crash', 'message': '%s: %s' % (type(e).__name__, Clean(e)[:300])}
    result = collections.OrderedDict()
    result['outcome'] = 'typed' if program.typing_engine else 'untyped'
    node_ref, read_ref, unfolded = Namer(program, rules)
    try:
      result['setup'] = [l for l in program.annotations.Preamble().split('\n') if l and not l.startswith('--')]
    except Exception as e:  # pylint: disable=broad-except
      result['setup'] = {'error': Clean(e)[:300]}
    by_name = collections.OrderedDict()
    for name, rule in program.rules:
      if name[0] != '@':
        by_name.setdefault(name, []).append(rule)
    own_library = any(n in library_names for n in own)
    predicates = []
    annotations = program.annotations
    for name, prules in by_name.items():
      if name in library_names and not own_library:
        continue
      entry = collections.OrderedDict()
      entry['ref'] = node_ref(name)
      entry['rules'] = len(prules)
      entry['distinct'] = any('distinct_denoted' in r for r in prules)
      try:
        entry['injectable'] = (len(prules) == 1 and not entry['distinct'] and annotations.OkInjection(name))
        ground = TableRef(program, name, node_ref, read_ref)
        entry['placement'] = 'table' if ground else ('cte' if annotations.With(name) else 'inline')
        if ground:
          entry['table'] = ground
        if annotations.OrderBy(name):
          entry['order_by'] = annotations.OrderBy(name)
        if annotations.LimitOf(name) is not None:
          entry['limit'] = annotations.LimitOf(name)
      except Exception as e:  # pylint: disable=broad-except
        entry['error'] = Clean(e)[:300]
      predicates.append(entry)
    result['predicates'] = predicates
    external = []
    for name in annotations.annotations['@Ground']:
      if name not in by_name:
        try:
          external.append({'ref': node_ref(name), 'table': TableRef(program, name, node_ref, read_ref)})
        except Exception as e:  # pylint: disable=broad-except
          external.append({'ref': node_ref(name), 'error': Clean(e)[:300]})
    result['external'] = external
    loops = Loops(program, node_ref)
    result['loops'] = loops
    loop_refs = {}
    try:
      for (name, _), loop in zip(program.annotations.Iterations().items(), loops):
        loop_refs[name] = loop['ref']
    except Exception:  # pylint: disable=broad-except
      pass
    result['recursion'] = [{'members': c['members'], 'style': c['style'], 'order': c['unfolding'].get('order'),
                            'socratic': bool(c['unfolding'].get('socratic')),
                            'neural': bool(c['unfolding'].get('neural'))} for c in unfolded]
    goals = own if args.goals == 'own' else [g for g in own if g == args.goals]
    result['goals'] = [Goal(program, g, node_ref, read_ref, loop_refs) for g in goals]
    return result

  def Write(result, f):
    """One line per predicate, loop and goal: small files, line diffs."""
    f.write('{\n')
    keys = list(result)
    for i, k in enumerate(keys):
      v = result[k]
      comma = ',' if i + 1 < len(keys) else ''
      if isinstance(v, list) and k in ('predicates', 'goals', 'loops', 'external', 'recursion'):
        f.write(' %s: [\n' % json.dumps(k))
        f.write(',\n'.join('  ' + json.dumps(x, ensure_ascii=True) for x in v))
        f.write('\n ]%s\n' % comma)
      else:
        f.write(' %s: %s%s\n' % (json.dumps(k), json.dumps(v, ensure_ascii=True), comma))
    f.write('}\n')

  commit = subprocess.run(['git', '-C', root, 'rev-parse', 'HEAD'], capture_output=True, text=True,
                          check=True).stdout.strip()
  os.makedirs(out, exist_ok=True)
  entries = []
  tally = collections.Counter()
  goal_tally = collections.Counter()
  totals = collections.Counter()
  os.chdir(root)
  started = time.time()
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
        rules = original_parse(f.read())['rule']
      t0 = time.time()
      result = One(rules)
      target = os.path.join(out, corpus, rel + '.json')
      os.makedirs(os.path.dirname(target), exist_ok=True)
      with open(target, 'w', encoding='utf-8', newline='\n') as f:
        Write(result, f)
      tally[result['outcome']] += 1
      counts = collections.Counter()
      for g in result.get('goals', []):
        k = 'ok' if g['outcome'] == 'ok' else g['type']
        counts[k] += 1
        goal_tally[k] += 1
        if g['outcome'] == 'ok':
          totals['statements'] += len(g['statements'])
          totals['tables'] += sum(1 for s in g['statements'] if s['kind'] == 'table')
          totals['externals'] += sum(1 for s in g['statements'] if s['kind'] == 'external')
          totals['ctes'] += sum(len(s.get('ctes', [])) for s in g['statements'])
          totals['goals_with_loops'] += bool(g['loops'])
          totals['loops_in_goals'] += len(g['loops'])
          totals['goals_with_tables'] += any(s['kind'] == 'table' for s in g['statements'])
          totals['inline_reads'] += sum(1 for r in g['reads'].values() for x in r if x[1] == 'inline')
          totals['nil_unions'] += len(g.get('nil', {}))
          totals['closure_goals'] += bool(g.get('closure'))
      totals['predicates'] += len(result.get('predicates', []))
      totals['program_loops'] += len(result.get('loops', []))
      entries.append({'corpus': corpus, 'path': rel, 'outcome': result['outcome'],
                      'predicates': len(result.get('predicates', [])), 'loops': len(result.get('loops', [])),
                      'goals': dict(counts), 'seconds': round(time.time() - t0, 2)})
  with open(os.path.join(out, 'manifest.json'), 'w', encoding='utf-8', newline='\n') as f:
    json.dump({'reference': root.replace('\\', '/'), 'commit': commit, 'files': entries,
               'totals': dict(totals), 'goals': dict(goal_tally)}, f, indent=1)
  print('%d programs: %s; %.0f s' % (len(entries), ', '.join('%d %s' % (n, k) for k, n in sorted(tally.items())),
                                     time.time() - started))
  print('goals: ' + ', '.join('%d %s' % (n, k) for k, n in sorted(goal_tally.items())))
  print('totals: ' + ', '.join('%d %s' % (n, k) for k, n in sorted(totals.items())))


if __name__ == '__main__':
  main()
