import duckdb
con = duckdb.connect()
con.execute("CREATE TABLE edge(col0 INT, col1 INT)")
con.execute("PRAGMA explain_output='optimized_only'")
q = "SELECT e.col0 FROM edge e WHERE NOT EXISTS (SELECT 1 FROM edge f WHERE f.col0 = e.col1)"
out = "\n".join(r[1] for r in con.execute("EXPLAIN " + q).fetchall())
import re
print([l.strip("│ ") for l in out.splitlines() if re.search(r"JOIN|Join Type|SCAN", l)])
q = "WITH RECURSIVE tc(a,b) AS (SELECT col0,col1 FROM edge UNION SELECT tc.a, e.col1 FROM tc JOIN edge e ON e.col0=tc.b) SELECT * FROM tc"
out = "\n".join(r[1] for r in con.execute("EXPLAIN " + q).fetchall())
print([l.strip("│ ") for l in out.splitlines() if re.search(r"[A-Z_]{4,}", l) and "─" not in l][:12])
