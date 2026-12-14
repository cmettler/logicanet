"""Dumps the structure the reference compiles every rule to (rung 5), for every program that parses, typed as DuckDB.

For every program of both corpora that parses, typed as a DuckDB program (every @Engine rewritten to "duckdb", as
tools/reference/dump_types.py does), builds LogicaProgram and compiles EVERY rule of EVERY predicate of
LogicaProgram.rules that is not an annotation (the program's, functor copies, the unfolding's machinery, the
library's) with the reference's own passes:

    SingleRuleSql = [DecorateCombineRule] -> ExtractRuleStructure -> RunInjections
                    -> ElliminateInternalVariables(assert_full_ellimination=True) -> UnificationsToConstraints
                    -> TypeInferenceForStructure -> nil check -> AsSql

RuleStructure.AsSql is replaced (in this process) by a function that writes the structure in a canonical form and
compiles its combines through the same SubqueryTranslator.TranslateRule the SQL printer would call; no SQL is
printed and no table is followed, so every rule is compiled by itself, with a fresh allocator, whatever its
predicate is reachable from.

Canonical structure (no generated name survives: x_N, t_N_P aliases, "# disambiguated with"):

  {"head": P, "distinct": bool,
   "tables":  [{"p": predicate, "fields": [f, ...]}, ...]   FROM items in order; fields = columns bound (vars_map order)
   "unnest":  [expr, ...]                                    lists unnested, in the structure's order (before sorting)
   "where":   [expr, ...]                                    constraints in order (leftover unifications last)
   "select":  [[field, expr], ...]                           in head order
   "group":   [field, ...]                                   only if distinct: the GROUP BY keys in SELECT order
   "error":   {"stage", "type", "message"}                   if compiling it failed after the structure was built}
  or {"nil": true} or {"error": {...}}.

  expr: {"col": [up, table, field]}  column `field` of FROM item number `table` of the query `up` levels out
        {"unnest": [up, index]}      the element of unnesting number `index`
        {"var": name}                a variable that is neither (does not occur when compilation succeeds)
        {"num": text} {"str": s} {"bool": b} {"null": 1} {"list": [expr]} {"pred": name}
        {"call": name, "args": [[field, expr], ...]} {"record": [[field, expr], ...]} {"field": [expr, name]}
        {"if": [[cond, then], ...], "else": expr}
        {"combine": structure}       an aggregation or negation subquery, compiled; null inside a `~` constraint
        every node with a type after TypeInferenceForStructure has "t": the rendered type.
  field: a number for a positional field, else its name ("*" for the whole row).

Per program <out>/<corpus>/<path>.json:
  "outcome", "message"  as dump_types.py (typed | untyped | type_error | compile_error | functor_error | crash)
  "predicates": [{"name", "library": bool, "compile": {"outcome": "ok"|"error", ...}, "rules": [{"text", ...structure}]}]
      "compile" is what PredicateSql(name) reports for the predicate as a whole (its first error: @OrderBy columns,
      a rule's error, "Single rule is nil", "All disjuncts are nil", several distinct rules).
  "library": "standard" when the library predicates compile as in an empty program (<out>/library_duckdb.json)
  "recursion", "origin": components as in the model dump; machinery predicate -> [member, phase]
      (template | portal | step | level<i> | final | copy<n>; a helper's copy takes the phase of its reader).

Run from the repository root with Python 3.12, after dump_parse.py (it imports dump_model.py and dump_types.py):

    python -X utf8 -B tools/reference/dump_cq.py --logica D:/repos/logica --out artifacts/reference/cq

Report 09 (docs/analysis/09-conjunctive-queries.md) §15.4 describes the oracle; its prototype is
docs/analysis/probes/cq/dump_cq.py.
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

ANSI = re.compile(r'\x1b\[[0-9;]*m')
HERE = os.path.dirname(os.path.abspath(__file__))


def Clean(text):
  return ANSI.sub('', str(text))


def F(k):
  return k if isinstance(k, (int, str)) else str(k)


def main():
  ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
  ap.add_argument('--logica', default=r'D:\repos\logica')
  ap.add_argument('--out', required=True)
  ap.add_argument('--corpora', default='artifacts/reference', help='where dump_parse.py wrote its manifests')
  ap.add_argument('--tools', default=HERE, help='dump_model.py, dump_types.py')
  ap.add_argument('--only')
  ap.add_argument('--no-types', action='store_true', help='leave "t" out')
  ap.add_argument('--no-library-cache', action='store_true',
                  help='parse the dialect library anew for every program, as the reference does')
  args = ap.parse_args()
  if sys.flags.utf8_mode != 1:
    sys.exit('Run with -X utf8.')
  root = os.path.abspath(args.logica)
  out = os.path.abspath(args.out)
  corpora = os.path.abspath(args.corpora)
  os.environ.pop('LOGICA_PARSER', None)
  sys.dont_write_bytecode = True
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
  import dump_model
  import dump_types

  library_text = dialects.Get('duckdb').LibraryProgram()
  if not args.no_library_cache:
    # The library is parsed again by every LogicaProgram (1.8 s); a deep copy of one parse is the same tree.
    original_parse = parse.ParseFile
    cache = {}

    def ParseFile(s, *a, **k):
      if s is library_text and not a and not k:
        if 'lib' not in cache:
          cache['lib'] = original_parse(s)
        return copy.deepcopy(cache['lib'])
      return original_parse(s, *a, **k)
    parse.ParseFile = ParseFile

  # ---- instrumentation -------------------------------------------------------------------------------------------
  # 'active' is set only while this driver compiles a rule: LogicaProgram's constructor compiles UDFs and
  # neural plans through the same methods, and those must run unchanged.
  state = {'last': None, 'scopes': [], 'stages': [], 'active': False}
  saved = {'SingleRuleSql': universe.LogicaProgram.SingleRuleSql,
           'RunInjections': universe.LogicaProgram.RunInjections,
           'U2C': rule_translate.RuleStructure.UnificationsToConstraints,
           'Extract': rule_translate.ExtractRuleStructure}

  saved_as_sql = rule_translate.RuleStructure.AsSql

  def SingleRuleSql(self, rule, allocator=None, external_vocabulary=None, is_combine=False, must_not_be_nil=False):
    if not state['active']:
      return saved['SingleRuleSql'](self, rule, allocator, external_vocabulary, is_combine, must_not_be_nil)
    state['stages'].append(['extract', False])
    try:
      return saved['SingleRuleSql'](self, rule, allocator, external_vocabulary, is_combine, must_not_be_nil)
    finally:
      state['failed_stage'] = state['stages'].pop()[0]

  def Extract(rule, names_allocator=None, external_vocabulary=None):
    s = saved['Extract'](rule, names_allocator, external_vocabulary)
    if state['active'] and state['stages'] and not state['stages'][-1][1]:
      state['stages'][-1][:] = ['inject', True]
    return s

  def RunInjections(self, s, allocator):
    r = saved['RunInjections'](self, s, allocator)
    if state['active'] and state['stages']:
      state['stages'][-1][0] = 'eliminate'
    return r

  def U2C(self):
    r = saved['U2C'](self)
    if state['active'] and state['stages']:
      state['stages'][-1][0] = 'types'
    return r

  def ErrorJson(e, stage):
    kind = ('type_error' if isinstance(e, infer.TypeErrorCaughtException) else
            'compile_error' if isinstance(e, rule_translate.RuleCompileException) else
            'assertion' if isinstance(e, AssertionError) else 'crash:' + type(e).__name__)
    return {'stage': stage, 'type': kind, 'message': Clean(e)[:2000]}

  def AsSql(self, subquery_encoder=None, flag_values=None):
    if not state['active'] or not state['stages']:
      # Not ours: LogicaProgram's constructor (UDFs, neural and socratic plans).
      return saved_as_sql(self, subquery_encoder, flag_values)
    state['stages'][-1][0] = 'sql'
    s = self
    aliases = list(s.tables.keys())
    unnest_vars = [u[0]['variable']['var_name'] for u in s.unnestings]
    own = {}
    for var, (table, field) in s.inv_vars_map.items():
      if table is None:
        own[var] = ('unnest', unnest_vars.index(var) if var in unnest_vars else '?' + str(var))
      else:
        own[var] = ('col', aliases.index(table) if table in aliases else '?' + str(table), F(field))
    external = s.external_vocabulary or {}
    errors = []

    def Var(name):
      if name not in external and name in own:
        r = own[name]
        return {r[0]: [0] + list(r[1:])}
      for up, scope in enumerate(reversed(state['scopes']), 1):
        if name in scope:
          r = scope[name]
          return {r[0]: [up] + list(r[1:])}
      if name in own:
        r = own[name]
        return {r[0]: [0] + list(r[1:])}
      return {'var': str(name)}

    def X(e, compile_combines=True):
      r = X1(e, compile_combines)
      if not args.no_types and isinstance(e, dict):
        t = e.get('type')
        if isinstance(t, dict) and 'rendered_type' in t:
          r['t'] = t['rendered_type']
      return r

    def Record(record, cc):
      return [[F(fv['field']), X(fv['value']['expression'], cc)] for fv in record['field_value']]

    def X1(e, cc):
      if 'variable' in e:
        return Var(e['variable']['var_name'])
      if 'literal' in e:
        l = e['literal']
        if 'the_number' in l:
          return {'num': str(l['the_number']['number'])}
        if 'the_string' in l:
          return {'str': str(l['the_string']['the_string'])}
        if 'the_bool' in l:
          return {'bool': str(l['the_bool']['the_bool'])}
        if 'the_null' in l:
          return {'null': 1}
        if 'the_list' in l:
          return {'list': [X(x, cc) for x in l['the_list']['element']]}
        if 'the_predicate' in l:
          return {'pred': str(l['the_predicate']['predicate_name'])}
        return {'literal?': sorted(l.keys())}
      if 'call' in e:
        return {'call': str(e['call']['predicate_name']), 'args': Record(e['call']['record'], cc)}
      if 'record' in e:
        return {'record': Record(e['record'], cc)}
      if 'subscript' in e:
        return {'field': [X(e['subscript']['record'], cc),
                          F(e['subscript']['subscript']['literal']['the_symbol']['symbol'])]}
      if 'implication' in e:
        i = e['implication']
        return {'if': [[X(x['condition'], cc), X(x['consequence'], cc)] for x in i['if_then']],
                'else': X(i['otherwise'], cc)}
      if 'combine' in e:
        if not cc:
          return {'combine': None}
        state['scopes'].append(own)
        state['last'] = None
        try:
          sql = subquery_encoder.TranslateRule(e['combine'], s.VarsVocabulary(), is_combine=True)
          child = {'nil': True} if sql.startswith('/* nil */') else state['last']
        except Exception as ex:  # pylint: disable=broad-except
          child = dict(state['last'] or {})
          if 'error' not in child:
            child['error'] = ErrorJson(ex, state['failed_stage'])
          errors.append(ex)
        finally:
          state['scopes'].pop()
        return {'combine': child}
      return {'expression?': sorted(e.keys())}

    canon = collections.OrderedDict()
    canon['head'] = s.this_predicate_name
    canon['distinct'] = bool(s.distinct_denoted)
    fields = collections.OrderedDict((a, []) for a in aliases)
    for (table, field), _ in s.vars_map.items():
      if table is not None and table in fields:
        fields[table].append(F(field))
    canon['tables'] = [{'p': s.tables[a], 'fields': fields[a]} for a in aliases]
    canon['select'] = [[F(k), X(v)] for k, v in s.select.items()]
    canon['unnest'] = [X(u[1]) for u in s.unnestings]
    canon['where'] = [X(c, c['call']['predicate_name'] != '~') for c in s.constraints]
    if s.distinct_denoted:
      canon['group'] = [F(k) for k in s.select.keys() if k in s.distinct_vars]
    # Reorder keys as documented.
    ordered = collections.OrderedDict((k, canon[k]) for k in ['head', 'distinct', 'tables', 'unnest', 'where',
                                                             'select', 'group'] if k in canon)
    state['last'] = ordered
    if not s.select:
      raise rule_translate.RuleCompileException('Tables with no columns are not allowed in StandardSQL, so they '
                                                'are not allowed in Logica.', s.full_rule_text)
    if errors:
      ordered['error'] = ErrorJson(errors[0], 'combine')
      raise errors[0]
    try:
      s.SortUnnestings()
    except rule_translate.RuleCompileException as ex:
      ordered['error'] = ErrorJson(ex, 'sql')
      raise
    return 'SELECT /* canonical */'

  universe.LogicaProgram.SingleRuleSql = SingleRuleSql
  universe.LogicaProgram.RunInjections = RunInjections
  rule_translate.RuleStructure.UnificationsToConstraints = U2C
  rule_translate.RuleStructure.AsSql = AsSql
  rule_translate.ExtractRuleStructure = Extract

  # ---- one program -----------------------------------------------------------------------------------------------
  def CompileRule(program, rule):
    state['last'] = None
    state['scopes'] = []
    state['stages'] = []
    state['active'] = True
    try:
      sql = program.SingleRuleSql(rule, None, None, False, False)
      node = {'nil': True} if sql.startswith('/* nil */') else state['last']
    except RecursionError:
      node = dict(state['last'] or {})
      node['error'] = {'stage': state.get('failed_stage'), 'type': 'crash:RecursionError', 'message': ''}
    except Exception as e:  # pylint: disable=broad-except
      node = dict(state['last'] or {})
      if 'error' not in node:
        node['error'] = ErrorJson(e, state.get('failed_stage'))
    finally:
      state['active'] = False
    result = collections.OrderedDict([('text', str(rule.get('full_text', '')))])
    result.update(node)
    return result

  def CompilePredicate(program, name):
    state['last'] = None
    state['scopes'] = []
    state['stages'] = []
    state['active'] = True
    try:
      program.PredicateSql(name)
      return {'outcome': 'ok'}
    except RecursionError:
      return {'outcome': 'error', 'type': 'crash:RecursionError', 'message': ''}
    except Exception as e:  # pylint: disable=broad-except
      r = ErrorJson(e, None)
      del r['stage']
      r['outcome'] = 'error'
      return r
    finally:
      state['active'] = False

  def Predicates(program, names):
    result = []
    by_name = collections.OrderedDict()
    for name, rule in program.rules:
      if name[0] != '@':
        by_name.setdefault(name, []).append(rule)
    for name, rules in by_name.items():
      if names is not None and name not in names:
        continue
      result.append(collections.OrderedDict([
          ('name', name),
          ('compile', CompilePredicate(program, name)),
          ('rules', [CompileRule(program, r) for r in rules])]))
    return result

  library_names = []
  for r in parse.ParseFile(library_text)['rule']:
    if r['head']['predicate_name'] not in library_names:
      library_names.append(r['head']['predicate_name'])
  empty = universe.LogicaProgram(parse.ParseFile('@Engine("duckdb");')['rule'])
  empty.InitializeExecution('cq')
  standard = Predicates(empty, set(library_names))
  standard_text = json.dumps(standard, sort_keys=True)

  def One(rules):
    rules = dump_types.ForceDuckDb(rules)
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
    program.InitializeExecution('cq')
    predicates = Predicates(program, None)
    lib = [p for p in predicates if p['name'] in library_names]
    own = [p for p in predicates if p['name'] not in library_names]
    if json.dumps(lib, sort_keys=True) == standard_text:
      result['library'] = 'standard'
      result['predicates'] = own
    else:
      result['library'] = 'own'
      for p in lib:
        p['library'] = True
      result['predicates'] = predicates
    try:
      components = dump_model.Recursion(rules, universe, functors, recursion_library)[3]
    except Exception:  # pylint: disable=broad-except
      components = []
    unfolded = [c for c in components if c['unfolded']]
    if unfolded:
      for c in unfolded:
        c['visible'] = c['unfolding'].get('visible', [m for m in c['members'] if '_MultBodyAggAux' not in m])
      names = set()

      def Collect(node):
        if 'predicate_name' in node:
          names.add(node['predicate_name'])
      for _, rule in program.rules:
        infer.Walk(rule, Collect)
      origin = dump_types.OriginMap(unfolded, names)
      members = set()
      for c in unfolded:
        members |= set(c['members'])
      # A helper's copy (X_MultBodyAggAux_fN) takes the phase of the rule that reads it.
      copy_phase = {}
      for head, rule in program.rules:
        phase = origin.get(head, (None, 'final' if head in members else None))[1]

        def Readers(node, phase=phase):
          if 'predicate_name' in node and origin.get(node['predicate_name'], ('', ''))[1].startswith('copy'):
            if phase and not phase.startswith('copy'):
              copy_phase[node['predicate_name']] = phase
        infer.Walk(rule, Readers)
      result['recursion'] = [{'members': c['members'], 'visible': c['visible'], 'style': c['style'],
                              'order': c['unfolding'].get('order'),
                              'socratic': bool(c['unfolding'].get('socratic')),
                              'neural': bool(c['unfolding'].get('neural'))} for c in unfolded]
      o = collections.OrderedDict()
      for name in sorted(origin):
        who, phase = origin[name]
        o[name] = [who, copy_phase.get(name, phase)]
      for c in unfolded:
        for m in c['members']:
          if m not in o:
            helper = c['style'] != 'vertical' and m not in c['visible']
            o[m] = [m, 'template' if helper else 'final']
      result['origin'] = o
    return result

  commit = subprocess.run(['git', '-C', root, 'rev-parse', 'HEAD'], capture_output=True, text=True,
                          check=True).stdout.strip()
  os.makedirs(out, exist_ok=True)
  with open(os.path.join(out, 'library_duckdb.json'), 'w', encoding='utf-8', newline='\n') as f:
    json.dump(standard, f, indent=1)

  entries = []
  tally = collections.Counter()
  rule_tally = collections.Counter()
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
        rules = parse.ParseFile(f.read())['rule']
      t0 = time.time()
      result = One(rules)
      target = os.path.join(out, corpus, rel + '.json')
      os.makedirs(os.path.dirname(target), exist_ok=True)
      with open(target, 'w', encoding='utf-8', newline='\n') as f:
        json.dump(result, f, indent=1, ensure_ascii=True)
      tally[result['outcome']] += 1
      counts = collections.Counter()
      for p in result.get('predicates', []):
        for r in p['rules']:
          k = ('nil' if r.get('nil') else
               'error:%s' % r['error']['stage'] if 'error' in r else 'ok')
          counts[k] += 1
          rule_tally[k] += 1
      entries.append({'corpus': corpus, 'path': rel, 'outcome': result['outcome'],
                      'library': result.get('library'), 'recursive': 'origin' in result,
                      'predicates': len(result.get('predicates', [])), 'rules': dict(counts),
                      'seconds': round(time.time() - t0, 2)})
  with open(os.path.join(out, 'manifest.json'), 'w', encoding='utf-8', newline='\n') as f:
    json.dump({'reference': root.replace('\\', '/'), 'commit': commit, 'files': entries}, f, indent=1)
  print('%d programs: %s; %d with unfolded recursion; %.0f s' % (
      len(entries), ', '.join('%d %s' % (n, k) for k, n in sorted(tally.items())),
      sum(1 for e in entries if e['recursive']), time.time() - started))
  print('rules: ' + ', '.join('%d %s' % (n, k) for k, n in sorted(rule_tally.items())))


if __name__ == '__main__':
  main()
