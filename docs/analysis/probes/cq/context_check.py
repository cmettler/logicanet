"""Is a rule's structure (after injection and elimination, generated names canonicalised) the same when the rule is
compiled by itself with a fresh allocator as when it is compiled on the way from a goal predicate, with the
allocator and execution state of that compilation?

For each program: (a) compiles every rule by itself (as dump_cq.py does) and collects the canonical structures,
combines included, one level at a time ("shallow": a combine inside is written {"combine": "..."}, its own
structure is collected separately when it is compiled); (b) runs the real FormattedPredicateSql(goal) and collects
the same picture of every structure that reaches the real AsSql. Reports whether every structure of (b) is among
those of (a).

  python -X utf8 -B context_check.py [regex over corpus paths, default integration_tests/duckdb_.*] [--goal Test]
"""
import collections
import copy
import json
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import cqlib  # noqa: E402
from compiler import universe, rule_translate  # noqa: E402

pattern = sys.argv[1] if len(sys.argv) > 1 and not sys.argv[1].startswith('--') else r'integration_tests/duckdb_.*'
goal = sys.argv[sys.argv.index('--goal') + 1] if '--goal' in sys.argv else 'Test'
CORPORA = 'D:/repos/logicanet/artifacts/reference'


def F(k):
  return k if isinstance(k, (int, str)) else str(k)


def Shallow(s, scopes):
  aliases = list(s.tables.keys())
  unnest_vars = [u[0]['variable']['var_name'] for u in s.unnestings]
  own = {}
  for var, (table, field) in s.inv_vars_map.items():
    if table is None:
      own[var] = ('unnest', unnest_vars.index(var) if var in unnest_vars else '?')
    else:
      own[var] = ('col', aliases.index(table) if table in aliases else '?', F(field))

  def Var(name):
    if name in own:
      return {own[name][0]: [0] + list(own[name][1:])}
    for up, scope in enumerate(reversed(scopes), 1):
      if name in scope:
        return {scope[name][0]: [up] + list(scope[name][1:])}
    return {'var': str(name)}

  def X(e):
    if 'variable' in e:
      return Var(e['variable']['var_name'])
    if 'literal' in e:
      l = e['literal']
      if 'the_list' in l:
        return {'list': [X(x) for x in l['the_list']['element']]}
      return {'lit': json.dumps(l, sort_keys=True, default=str)}
    if 'call' in e:
      return {'call': str(e['call']['predicate_name']),
              'args': [[F(fv['field']), X(fv['value']['expression'])] for fv in e['call']['record']['field_value']]}
    if 'record' in e:
      return {'record': [[F(fv['field']), X(fv['value']['expression'])] for fv in e['record']['field_value']]}
    if 'subscript' in e:
      return {'field': [X(e['subscript']['record']),
                        F(e['subscript']['subscript']['literal']['the_symbol']['symbol'])]}
    if 'implication' in e:
      i = e['implication']
      return {'if': [[X(x['condition']), X(x['consequence'])] for x in i['if_then']], 'else': X(i['otherwise'])}
    if 'combine' in e:
      return {'combine': '...'}
    return {'?': sorted(e.keys())}

  fields = collections.OrderedDict((a, []) for a in aliases)
  for (table, field), _ in s.vars_map.items():
    if table is not None and table in fields:
      fields[table].append(F(field))
  canon = {'head': s.this_predicate_name, 'distinct': bool(s.distinct_denoted),
           'tables': [[s.tables[a], fields[a]] for a in aliases],
           'select': [[F(k), X(v)] for k, v in s.select.items()],
           'unnest': [X(u[1]) for u in s.unnestings],
           'where': [X(c) for c in s.constraints],
           'group': [F(k) for k in s.select.keys() if k in s.distinct_vars],
           'depth': len(scopes)}
  return json.dumps(canon, sort_keys=True), own


def Run(text):
  rules = cqlib.Parse(text)
  program = universe.LogicaProgram(rules)
  if goal not in program.defined_predicates:
    return None
  real_as_sql = rule_translate.RuleStructure.AsSql
  real_single = universe.LogicaProgram.SingleRuleSql
  scopes = []
  pending = []  # scope of the structure whose AsSql is running, pushed when a combine is compiled from it
  collected = []
  running = []

  def Single(self, rule, allocator=None, external_vocabulary=None, is_combine=False, must_not_be_nil=False):
    if is_combine:
      scopes.append(running[-1])
    else:
      saved_scopes = scopes[:]
      del scopes[:]
    try:
      return real_single(self, rule, allocator, external_vocabulary, is_combine, must_not_be_nil)
    finally:
      if is_combine:
        scopes.pop()
      else:
        scopes[:] = saved_scopes

  def AsSqlContext(self, subquery_encoder=None, flag_values=None):
    text, own = Shallow(self, scopes)
    collected.append(text)
    running.append(own)
    try:
      return real_as_sql(self, subquery_encoder, flag_values)
    finally:
      running.pop()

  def AsSqlIsolated(self, subquery_encoder=None, flag_values=None):
    text, own = Shallow(self, scopes)
    collected.append(text)
    running.append(own)
    try:
      def Find(e):
        if isinstance(e, list):
          for x in e:
            Find(x)
        elif isinstance(e, dict):
          if 'combine' in e:
            try:
              subquery_encoder.TranslateRule(e['combine'], self.VarsVocabulary(), is_combine=True)
            except Exception:  # pylint: disable=broad-except
              pass
          for k, v in e.items():
            if k not in ('combine', 'type'):
              Find(v)
      Find(list(self.select.values()))
      Find([u[1] for u in self.unnestings])
      Find([c for c in self.constraints if c['call']['predicate_name'] != '~'])
    finally:
      running.pop()
    return 'SELECT 1'

  universe.LogicaProgram.SingleRuleSql = Single
  try:
    # (a) every rule by itself
    rule_translate.RuleStructure.AsSql = AsSqlIsolated
    program.InitializeExecution('cq')
    for name, rule in program.rules:
      if name[0] != '@':
        try:
          program.SingleRuleSql(rule, None, None, False, False)
        except Exception:  # pylint: disable=broad-except
          pass
    isolated = set(collected)
    del collected[:]
    # (b) the goal, with the real printer
    rule_translate.RuleStructure.AsSql = AsSqlContext
    try:
      program.FormattedPredicateSql(goal)
      error = None
    except Exception as e:  # pylint: disable=broad-except
      error = '%s: %s' % (type(e).__name__, cqlib.Clean(e)[:100])
    in_context = list(collected)
  finally:
    rule_translate.RuleStructure.AsSql = real_as_sql
    universe.LogicaProgram.SingleRuleSql = real_single
  missing = [t for t in in_context if t not in isolated]
  return len(isolated), len(in_context), len(set(in_context)), missing, error


total = collections.Counter()
os.chdir(cqlib.LOGICA)
for corpus in ['parse', 'quirks']:
  manifest = json.load(open(os.path.join(CORPORA, corpus, 'manifest.json'), encoding='utf-8'))
  sources = manifest.get('sources', manifest['reference'])
  for file in manifest['files']:
    if file['outcome'] != 'rules' or not re.search(pattern, file['path']):
      continue
    try:
      r = Run(open(os.path.join(sources, file['path']), encoding='utf-8').read())
    except Exception as e:  # pylint: disable=broad-except
      total['program does not build'] += 1
      continue
    if r is None:
      total['no %s' % goal] += 1
      continue
    isolated, n, distinct, missing, error = r
    total['programs'] += 1
    total['structures compiled from the goal'] += n
    total['distinct'] += distinct
    total['not among the isolated ones'] += len(missing)
    if error:
      total['goal fails to compile'] += 1
    if missing:
      print('DIFFERENT %s: %d of %d' % (file['path'], len(missing), n))
      print('   ', missing[0][:600])
print(dict(total))
