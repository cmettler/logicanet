# run_capped.py <file.l> <Pred> <cap>: runs a plan with every iteration's repetitions cut to <cap>,
# to watch a loop that would not end (1e9 rounds). Prints the executions, the stop checks and the result.
import sys
import ralib
program = ralib.Load(sys.argv[1])
recorder, execution, sql = ralib.Compile(program, sys.argv[2])
for name, it in execution.iterations.items():
  print('iteration %s: repetitions %s -> %s, stop_signal %s' % (name, it['repetitions'], sys.argv[3], bool(it['stop_signal'])))
  it['repetitions'] = int(sys.argv[3])
results, log, runs, connection = ralib.Trace([execution])
print('executions: %s' % ralib.Compress(log))
print('stop checks that fired: %s' % [e[1:3] for e in log if e[0] == 'stop?' and e[4]])
for predicate, (header, rows) in results.items():
  print('result %s %s: %s' % (predicate, header, sorted(rows, key=repr)[:20]))
for name in execution.iterations:
  for p in execution.iterations[name]['predicates']:
    if p.endswith('_fixpoint'):
      print('%s rows: %s' % (p, connection.sql('select count(*) from logica_home.%s' % p).fetchall()))
      main = p[:-len('_fixpoint')]
      print('%s_portal rows: %s' % (main, connection.sql('select count(*) from logica_home.%s_portal' % main).fetchall()))
print(connection.sql("select (select array_agg(x) from (select 1 as x where 1 = 0)) = (select array_agg(x) from (select 1 as x where 1 = 0)) as empty_equals_empty").fetchall())
