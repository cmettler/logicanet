# bulk_functions.py: which of the reference's "bulk" functions (common/data/processed_functions.py: the BigQuery
# catalogue, CamelCase name -> SQL name) name a function that exists in DuckDB 1.5.2 (Python client) and 2.0.1 (CLI).
# Existence only (duckdb_functions()); arity and argument types are not checked.
import os, sys, json
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..'))
import resultlib as rl
from compiler import expr_translate, dialects
QL = expr_translate.QL
QL.InstallBulkFunctionsOfStandardSQL()
bulk = {k: v.split('(')[0] for k, v in QL.BULK_FUNCTIONS.items()}
overridden = set(QL.BUILT_IN_FUNCTIONS) | set(dialects.DuckDB().BuiltInFunctions())
py, cli = rl.PythonConnection(), rl.CliConnection()
names = {}
for label, c in (('1.5.2', py), ('2.0.1', cli)):
  rows = c.query("select distinct lower(function_name) as n from duckdb_functions()")[2]
  names[label] = {r[0] for r in rows}
py.close(); cli.close()
both, neither, only152, only201 = [], [], [], []
for name, sql in sorted(bulk.items()):
  if name in overridden:
    continue
  a, b = sql.lower() in names['1.5.2'], sql.lower() in names['2.0.1']
  (both if a and b else neither if not a and not b else only152 if a else only201).append(name)
print('bulk functions: %d; overridden by BUILT_IN_FUNCTIONS or the DuckDB dialect: %d' % (len(bulk), len([n for n in bulk if n in overridden])))
print('exist in both versions (%d): %s' % (len(both), ' '.join(both)))
print('exist in neither (%d): %s' % (len(neither), ' '.join(neither)))
print('only 1.5.2 (%d): %s' % (len(only152), ' '.join(only152)))
print('only 2.0.1 (%d): %s' % (len(only201), ' '.join(only201)))
print('functions in duckdb_functions(): 1.5.2 %d, 2.0.1 %d' % (len(names['1.5.2']), len(names['2.0.1'])))
