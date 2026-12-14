"""Shared helpers of the rung-5 probes: load a program as the reference's compiler does, and capture every
RuleStructure that SingleRuleSql builds, at four stages:

  extract    after rule_translate.ExtractRuleStructure (before injection)
  inject     after LogicaProgram.RunInjections
  eliminate  after ElliminateInternalVariables(assert_full_ellimination=True) and UnificationsToConstraints
  typed      just before RuleStructure.AsSql (after TypeInferenceForStructure and the nil check)

Nothing in the reference is edited: methods are wrapped at run time, in this process only.
The reference checkout is read-only; run with -B.
"""

import collections
import copy
import json
import os
import re
import sys

sys.dont_write_bytecode = True
LOGICA = os.environ.get('LOGICA_ROOT', 'D:/repos/logica')
sys.path.insert(0, LOGICA)
os.environ.pop('LOGICA_PARSER', None)

from parser_py import parse  # noqa: E402
from compiler import universe  # noqa: E402
from compiler import rule_translate  # noqa: E402
from compiler import functors  # noqa: E402
from type_inference.research import infer  # noqa: E402
from type_inference.research import reference_algebra  # noqa: E402

ANSI = re.compile(r'\x1b\[[0-9;]*m')


def Clean(s):
  return ANSI.sub('', str(s))


def ForceDuckDb(rules):
  for r in rules:
    if r['head']['predicate_name'] == '@Engine':
      e = r['head']['record']['field_value'][0]['value']['expression']
      if 'literal' in e and 'the_string' in e['literal']:
        e['literal']['the_string']['the_string'] = 'duckdb'
  return rules


def Parse(text, force_duckdb=True, import_root=None):
  rules = parse.ParseFile(text, import_root=import_root)['rule']
  if force_duckdb:
    ForceDuckDb(rules)
  return rules


def Field(k):
  return '#%d' % k if isinstance(k, int) else str(k)


def TypeOf(e):
  t = e.get('type') if isinstance(e, dict) else None
  if not isinstance(t, dict):
    return None
  return t.get('rendered_type')


def E(e, types=False):
  """An expression as text. Combines are written combine{head :- body}."""
  def T(text):
    if types and TypeOf(e) is not None:
      return '%s:%s' % (text, TypeOf(e))
    return text
  if not isinstance(e, dict):
    return repr(e)
  if 'variable' in e:
    return T('$' + str(e['variable']['var_name']))
  if 'literal' in e:
    l = e['literal']
    if 'the_number' in l:
      return T(str(l['the_number']['number']))
    if 'the_string' in l:
      return T(json.dumps(l['the_string']['the_string']))
    if 'the_bool' in l:
      return T(str(l['the_bool']['the_bool']))
    if 'the_null' in l:
      return T('null')
    if 'the_list' in l:
      return T('[%s]' % ', '.join(E(x, types) for x in l['the_list']['element']))
    if 'the_predicate' in l:
      return T('pred:' + l['the_predicate']['predicate_name'])
    if 'the_symbol' in l:
      return T('sym:' + str(l['the_symbol']['symbol']))
    return T('lit?%r' % l)
  if 'call' in e:
    return T('%s(%s)' % (e['call']['predicate_name'], Rec(e['call']['record'], types)))
  if 'record' in e:
    return T('{%s}' % Rec(e['record'], types))
  if 'subscript' in e:
    return T('%s.%s' % (E(e['subscript']['record'], types),
                        Field(e['subscript']['subscript']['literal']['the_symbol']['symbol'])))
  if 'combine' in e:
    return T('combine{%s}' % RuleText(e['combine'], types))
  if 'implication' in e:
    i = e['implication']
    return T('if(%s; else %s)' % ('; '.join('%s -> %s' % (E(x['condition'], types), E(x['consequence'], types))
                                            for x in i['if_then']), E(i['otherwise'], types)))
  return 'expr?%r' % sorted(e.keys())


def Rec(record, types=False):
  parts = []
  for fv in record['field_value']:
    v = fv['value']
    if 'aggregation' in v:
      a = v['aggregation']
      text = 'AGG[%s]' % (E(a['expression'], types) if 'expression' in a else
                          '%s %s' % (a.get('operator'), E(a.get('argument'), types)))
    else:
      text = E(v['expression'], types)
    ex = ' except(%s)' % ','.join(fv['except']) if 'except' in fv else ''
    parts.append('%s%s: %s' % (Field(fv['field']), ex, text))
  return ', '.join(parts)


def Conj(c, types=False):
  if 'predicate' in c:
    return '%s(%s)' % (c['predicate']['predicate_name'], Rec(c['predicate']['record'], types))
  if 'unification' in c:
    return '%s == %s' % (E(c['unification']['left_hand_side'], types), E(c['unification']['right_hand_side'], types))
  if 'inclusion' in c:
    return '%s in %s' % (E(c['inclusion']['element'], types), E(c['inclusion']['list'], types))
  if 'disjunction' in c:
    return 'OR(%s)' % ' | '.join(Conj(d, types) for d in c['disjunction']['disjunct'])
  if 'conjunction' in c:
    return 'AND(%s)' % ', '.join(Conj(d, types) for d in c['conjunction']['conjunct'])
  return 'conj?%r' % sorted(c.keys())


def RuleText(rule, types=False):
  head = '%s(%s)' % (rule['head']['predicate_name'], Rec(rule['head']['record'], types))
  if 'distinct_denoted' in rule:
    head += ' distinct'
  if 'body' in rule:
    return '%s :- %s' % (head, ', '.join(Conj(c, types) for c in rule['body']['conjunction']['conjunct']))
  return head


def Snap(s, types=False):
  """A picture of a RuleStructure that does not alias it."""
  return collections.OrderedDict([
      ('predicate', s.this_predicate_name),
      ('distinct_denoted', bool(s.distinct_denoted)),
      ('tables', [[a, p] for a, p in s.tables.items()]),
      ('vars_map', [[t, Field(f), v] for (t, f), v in s.vars_map.items()]),
      ('inv_vars_map', [[v, t, Field(f)] for v, (t, f) in s.inv_vars_map.items()]),
      ('unifications', [[E(u['left'], types), E(u['right'], types)] for u in s.vars_unification]),
      ('constraints', [E(c, types) for c in s.constraints]),
      ('select', [[Field(k), E(v, types)] for k, v in s.select.items()]),
      ('unnestings', [[E(a, types), E(b, types)] for a, b in s.unnestings]),
      ('distinct_vars', [Field(k) for k in s.distinct_vars]),
      ('external_vocabulary', (None if s.external_vocabulary is None else
                               [[k, v] for k, v in s.external_vocabulary.items()])),
      ('allocator', [s.allocator.aux_var_num, s.allocator.table_num]),
  ])


class Capture(object):
  """Wraps the reference's passes and records each SingleRuleSql call as a node of a tree.

  node: {'rule_head', 'is_combine', 'stages': {name: Snap}, 'children': [...], 'sql', 'error', 'outcome'}
  Children are the SingleRuleSql calls made while this one was running: combines (through TranslateRule) and the
  rules of CTEs, grounded tables and inline subqueries (through TranslateTable -> PredicateSql).
  """

  def __init__(self, types=False, keep_structures=False):
    self.roots = []
    self.stack = []
    self.types = types
    self.keep = keep_structures
    self.injections = []  # (caller predicate, alias, callee) in order
    self._saved = {}

  def __enter__(self):
    cap = self
    P = universe.LogicaProgram
    RS = rule_translate.RuleStructure
    self._saved = {
        'SingleRuleSql': P.SingleRuleSql, 'RunInjections': P.RunInjections,
        'U2C': RS.UnificationsToConstraints, 'AsSql': RS.AsSql,
        'Extract': rule_translate.ExtractRuleStructure,
        'Inject': universe.InjectStructure,
    }
    saved = self._saved

    def SingleRuleSql(self, rule, allocator=None, external_vocabulary=None, is_combine=False,
                      must_not_be_nil=False):
      node = collections.OrderedDict([
          ('head', rule['head']['predicate_name']), ('is_combine', is_combine),
          ('rule', RuleText(rule)), ('fresh_allocator', allocator is None),
          ('stages', collections.OrderedDict()), ('children', []), ('sql', None), ('outcome', None)])
      node['_rule'] = rule
      (cap.stack[-1]['children'] if cap.stack else cap.roots).append(node)
      cap.stack.append(node)
      node['_pending_extract'] = True
      try:
        sql = saved['SingleRuleSql'](self, rule, allocator, external_vocabulary, is_combine, must_not_be_nil)
        node['sql'] = sql
        node['outcome'] = 'nil' if sql.startswith('/* nil */') else 'sql'
        return sql
      except Exception as e:  # pylint: disable=broad-except
        if node['outcome'] is None:
          node['outcome'] = 'error'
          node['error'] = '%s: %s' % (type(e).__name__, Clean(e))
        raise
      finally:
        cap.stack.pop()

    def Extract(rule, names_allocator=None, external_vocabulary=None):
      s = saved['Extract'](rule, names_allocator, external_vocabulary)
      if cap.stack and cap.stack[-1].pop('_pending_extract', False):
        cap.stack[-1]['stages']['extract'] = Snap(s, cap.types)
        cap.stack[-1]['_s'] = s
      return s

    def RunInjections(self, s, allocator):
      node = cap.stack[-1] if cap.stack else None
      r = saved['RunInjections'](self, s, allocator)
      if node is not None and node.get('_s') is s:
        node['stages']['inject'] = Snap(s, cap.types)
      return r

    def U2C(self):
      r = saved['U2C'](self)
      node = cap.stack[-1] if cap.stack else None
      if node is not None and node.get('_s') is self:
        node['stages']['eliminate'] = Snap(self, cap.types)
      return r

    def AsSql(self, subquery_encoder=None, flag_values=None):
      node = cap.stack[-1] if cap.stack else None
      if node is not None and node.get('_s') is self:
        node['stages']['typed'] = Snap(self, True)
        if cap.keep:
          node['structure'] = self
      return saved['AsSql'](self, subquery_encoder, flag_values)

    P.SingleRuleSql = SingleRuleSql
    P.RunInjections = RunInjections
    RS.UnificationsToConstraints = U2C
    RS.AsSql = AsSql
    rule_translate.ExtractRuleStructure = Extract
    return self

  def __exit__(self, *a):
    P = universe.LogicaProgram
    RS = rule_translate.RuleStructure
    P.SingleRuleSql = self._saved['SingleRuleSql']
    P.RunInjections = self._saved['RunInjections']
    RS.UnificationsToConstraints = self._saved['U2C']
    RS.AsSql = self._saved['AsSql']
    rule_translate.ExtractRuleStructure = self._saved['Extract']
    return False


def Strip(node):
  """Removes private keys (objects) from a capture tree."""
  if isinstance(node, list):
    return [Strip(n) for n in node]
  r = collections.OrderedDict((k, v) for k, v in node.items() if not k.startswith('_') and k != 'structure')
  r['children'] = Strip(node['children'])
  return r


def PrintSnap(snap, indent='', out=sys.stdout):
  w = lambda text: print(indent + text, file=out)
  w('tables:      ' + ', '.join('%s=%s' % (a, p) for a, p in snap['tables']))
  w('vars_map:    ' + ', '.join('%s.%s->%s' % (t, f, v) for t, f, v in snap['vars_map']))
  if [[v, t, f] for t, f, v in snap['vars_map']] != snap['inv_vars_map']:
    w('inv_vars_map:' + ', '.join('%s->%s.%s' % (v, t, f) for v, t, f in snap['inv_vars_map']))
  for l, r in snap['unifications']:
    w('unify:       %s == %s' % (l, r))
  for c in snap['constraints']:
    w('constraint:  ' + c)
  for a, b in snap['unnestings']:
    w('unnest:      %s in %s' % (a, b))
  for k, v in snap['select']:
    w('select:      %s = %s' % (k, v))
  if snap['distinct_denoted']:
    w('distinct:    group by [%s]' % ', '.join(snap['distinct_vars']))
  if snap['external_vocabulary'] is not None:
    w('external:    ' + ', '.join('%s=>%s' % (k, v) for k, v in snap['external_vocabulary']))
  w('allocator:   next x_%d, next t_%d' % tuple(snap['allocator']))


def PrintTree(nodes, stages=('extract', 'inject', 'eliminate', 'typed'), sql=False, indent='', out=sys.stdout,
              tables=True, top=True):
  for n in nodes:
    if not tables and not top and not n['is_combine']:
      continue
    print('%s== %s%s  [%s]%s' % (indent, 'COMBINE of ' if n['is_combine'] else 'RULE ', n['rule'], n['outcome'],
                                 '  (fresh allocator)' if n['fresh_allocator'] else ''), file=out)
    if n.get('error'):
      print('%s   error: %s' % (indent, n['error']), file=out)
    for st in stages:
      if st in n['stages']:
        print('%s  -- %s' % (indent, st), file=out)
        PrintSnap(n['stages'][st], indent + '     ', out)
    if sql and n['sql']:
      print('%s  -- sql' % indent, file=out)
      for line in n['sql'].split('\n'):
        print('%s     | %s' % (indent, line), file=out)
    PrintTree(n['children'], stages, sql, indent + '      ', out, tables, False)


def Compile(text, pred, force_duckdb=True, types=False, user_flags=None, import_root=None, keep=False):
  """Returns (program, capture, sql or None, error or None)."""
  cap = Capture(types=types, keep_structures=keep)
  sql, error = None, None
  try:
    rules = Parse(text, force_duckdb, import_root)
    program = universe.LogicaProgram(rules, user_flags=user_flags)
  except Exception as e:  # pylint: disable=broad-except
    return None, cap, None, 'BUILD %s: %s' % (type(e).__name__, Clean(e))
  with cap:
    try:
      sql = program.FormattedPredicateSql(pred)
    except rule_translate.RuleCompileException as e:
      error = 'RuleCompileException: ' + Clean(e)
    except infer.TypeErrorCaughtException as e:
      error = 'TypeErrorCaughtException: ' + Clean(e)
    except AssertionError as e:
      error = 'AssertionError: ' + Clean(e)
    except Exception as e:  # pylint: disable=broad-except
      error = '%s: %s' % (type(e).__name__, Clean(e))
  return program, cap, sql, error
