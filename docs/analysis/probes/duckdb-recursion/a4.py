import sys; sys.path.insert(0, r"<scratchpad>\rec")
from h import case
DAG = "CREATE TABLE g(a INT, b INT); INSERT INTO g VALUES (1,2),(1,3),(2,4),(3,4),(4,5),(4,6),(5,7),(6,7);"
case("P1 path counting Sum= on DAG via USING KEY UNION sum (expect 1:1,2:1,3:1,4:2,5:2,6:2,7:4)", DAG + "WITH RECURSIVE pc(x, n) USING KEY (x, sum(n)) AS (SELECT 1, 1::BIGINT UNION SELECT g.b, pc.n FROM pc JOIN g ON g.a = pc.x) SELECT * FROM pc ORDER BY x;")
case("P1b path counting with explicit increments (delta) via UNION ALL frontier", DAG + "WITH RECURSIVE pc(x, n) USING KEY (x, sum(n)) AS (SELECT 1, 1::BIGINT UNION ALL SELECT g.b, pc.n FROM pc JOIN g ON g.a = pc.x) SELECT * FROM pc ORDER BY x;")
case("P1c path counting via plain UNION ALL then group (reference)", DAG + "WITH RECURSIVE p(x) AS (SELECT 1 UNION ALL SELECT g.b FROM p JOIN g ON g.a=p.x) SELECT x, count(*) FROM p GROUP BY x ORDER BY x;")
case("P2 global data-dependent stop: iterate x_{i+1}=x_i/2 for all keys until max change < eps", """WITH RECURSIVE s(k, x, chg) USING KEY (k) AS (
  SELECT i, 1000.0*(i+1), 1e9 FROM range(3) t(i)
  UNION ALL
  SELECT k, x/2, x/2 FROM s WHERE (SELECT max(chg) FROM recurring.s) > 1
) SELECT k, x FROM s ORDER BY k;""")
case("P2b global stop via plain UNION ALL + iteration column (Logica-like stop condition)", """WITH RECURSIVE s(it, k, x, done) AS (
  SELECT 0, i, 1000.0*(i+1), false FROM range(3) t(i)
  UNION ALL
  SELECT it+1, k, x/2, max(x/2) OVER () < 1 FROM s WHERE NOT done
) SELECT max(it), list(x ORDER BY k) FILTER (WHERE it = (SELECT max(it) FROM s)) FROM s;""")
case("P3 max_execution_time stops runaway recursion", "SET max_execution_time=2000; WITH RECURSIVE t(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM t) SELECT count(*) FROM t;", timeout=20)
case("P4 depth bound N via column (fixed-depth, Logica-like)", "WITH RECURSIVE tc(a,b,d) AS (SELECT a,b,0 FROM e UNION SELECT tc.a, e.b, d+1 FROM tc JOIN e ON tc.b=e.a WHERE d < 2) SELECT count(DISTINCT (a,b)) FROM tc;")
case("P5 EXPLAIN plain recursive CTE", "EXPLAIN WITH RECURSIVE tc(a,b) AS (SELECT a,b FROM e UNION SELECT tc.a, e.b FROM tc JOIN e ON tc.b=e.a) SELECT count(*) FROM tc;", maxlen=3000, cmp15=False)
