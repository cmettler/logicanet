# both.py <file.sql> : runs every statement of the file on the Python client (duckdb 1.5.2) and on the DuckDB 2.0.1
# CLI, each on one connection per file, and prints rows (or the error) of both; DIFF marks where they differ.
# Statements are separated by lines starting with "-- @" (the rest of the line is the label). A statement whose
# label starts with "!" is executed without fetching (DDL).
import sys, os, json, re
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..'))
import resultlib as rl
text = open(sys.argv[1], encoding='utf-8').read()
parts = re.split(r'^-- @(.*)$', text, flags=re.M)
py = rl.PythonConnection(); cli = rl.CliConnection(cwd=os.path.join(os.path.dirname(os.path.abspath(__file__)), 'out'))
print('python client duckdb %s | cli %s' % (py.version, cli.version))
diffs = 0
for i in range(1, len(parts), 2):
  label, sql = parts[i].strip(), parts[i + 1].strip()
  out = []
  for c in (py, cli):
    try:
      if label.startswith('!'):
        c.execute(sql); out.append('ok')
      else:
        h, t, rows = c.query(sql)
        parsed = [rl.ParseType(x) if x != '"NULL"' else ('atom', 'INTEGER') for x in t]
        out.append((list(zip(h, t)), [[rl.Canon(v, p) for v, p in zip(r, parsed)] for r in rows]))
    except Exception as e:
      out.append('ERROR ' + rl.Clean(e).strip().split('\n')[0][:230])
  same = out[0] == out[1] or (isinstance(out[0], tuple) and isinstance(out[1], tuple) and
                              rl.SameCanon(out[0][1], out[1][1]) != 'differs' and
                              [x[0] for x in out[0][0]] == [x[0] for x in out[1][0]])
  both_err = isinstance(out[0], str) and isinstance(out[1], str) and out[0].startswith('ERROR') and out[1].startswith('ERROR')
  print('-- %s%s' % (label, '' if same or both_err else '   <<< DIFF'))
  print('   ' + ' '.join(sql.split())[:260])
  def Show(o):
    if isinstance(o, str): return o
    return '%s %s' % (json.dumps(o[1], ensure_ascii=False)[:600], [x[1] for x in o[0]])
  if same:
    print('   both: ' + Show(out[0]))
  else:
    diffs += 0 if both_err else 1
    print('   1.5.2: ' + Show(out[0])); print('   2.0.1: ' + Show(out[1]))
print('DIFFS: %d' % diffs)
py.close(); cli.close()
