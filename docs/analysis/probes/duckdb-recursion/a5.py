import sys; sys.path.insert(0, r"<scratchpad>\rec")
from h import case
DAG = "CREATE TABLE g(a INT, b INT); INSERT INTO g VALUES (1,2),(2,3),(1,3),(3,4);"
case("P1d unbalanced DAG path count, USING KEY UNION sum (correct: 1:1,2:1,3:2,4:2)", DAG + "WITH RECURSIVE pc(x, n) USING KEY (x, sum(n)) AS (SELECT 1, 1::BIGINT UNION SELECT g.b, pc.n FROM pc JOIN g ON g.a = pc.x) SELECT * FROM pc ORDER BY x;", cmp15=False)
case("P1e unbalanced DAG path count, USING KEY UNION ALL sum (raw frontier = per-path increments)", DAG + "WITH RECURSIVE pc(x, n) USING KEY (x, sum(n)) AS (SELECT 1, 1::BIGINT UNION ALL SELECT g.b, pc.n FROM pc JOIN g ON g.a = pc.x) SELECT * FROM pc ORDER BY x;", cmp15=False)
case("P1f Logica-style naive recompute with fixed depth: D_{i+1} = Sum over D_i (UNION ALL, iteration column)", DAG + """WITH RECURSIVE it(i, x, n) AS (
  SELECT 0, 1, 1::BIGINT
  UNION ALL
  SELECT i+1, x, sum(n) FROM (
    SELECT it.i, g.b AS x, it.n FROM it JOIN g ON g.a = it.x
    UNION ALL SELECT it.i, 1, 1 FROM it WHERE it.x = 1 AND false
  ) GROUP BY i, x HAVING i < 8
) SELECT x, sum(n) FROM it GROUP BY x ORDER BY x;""", cmp15=False)
case("M1 MATERIALIZED CTE", "WITH m AS MATERIALIZED (SELECT a, b FROM e) SELECT count(*) FROM m m1 JOIN m m2 ON m1.b=m2.a;")
case("M2 query() table function", "SELECT * FROM query('SELECT 42 AS x, ' || 7 || ' AS y');")
case("M3 query_table()", "SELECT count(*) FROM query_table('e');")
case("M4 query() with recursive CTE text built from string", "SELECT * FROM query('WITH RECURSIVE t(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM t WHERE n<' || 3 || ') SELECT list(n) FROM t');")
case("M4b query() with non-constant argument (column)", "SELECT (SELECT * FROM query(s)) FROM (VALUES ('SELECT 1')) v(s);")
case("M5 table macro", "CREATE MACRO tc(edges) AS TABLE WITH RECURSIVE t(a,b) AS (SELECT a,b FROM query_table(edges) UNION SELECT t.a, x.b FROM t JOIN query_table(edges) x ON t.b=x.a) SELECT * FROM t; SELECT count(*) FROM tc('e');")
case("M5b table macro with table-name parameter used directly", "CREATE MACRO tc2(edges) AS TABLE WITH RECURSIVE t(a,b) AS (SELECT a,b FROM edges UNION SELECT t.a, x.b FROM t JOIN edges x ON t.b=x.a) SELECT * FROM t; SELECT count(*) FROM tc2(e);")
case("M6 lambdas / list functions", "SELECT list_transform([1,2,3], lambda x: x*2), list_filter([1,2,3], lambda x: x>1), list_reduce([1,2,3], lambda a,b: a+b);")
case("M7 unnest recursive := true", "SELECT unnest([[1,2],[3]], recursive := true);")
case("M8 unnest struct recursive", "SELECT unnest({'a': 1, 'b': {'c': 2}}, recursive := true);")
case("M9 VARIANT type", "SELECT 42::VARIANT AS v, typeof(v), [1,'a']::VARIANT[]::VARCHAR;")
case("M10 MAP / STRUCT / JSON", "SELECT MAP {'a': 1}, {'x': 1, 'y': [1,2]}, '{\"a\":1}'::JSON->>'a';")
case("M11 DML CTE (WITH ... INSERT)", "CREATE TABLE o(x INT); WITH ins AS (INSERT INTO o VALUES (1),(2) RETURNING x) SELECT sum(x) FROM ins;")
case("M12 recursive CTE inside table macro + USING KEY", "CREATE MACRO sssp(src) AS TABLE WITH RECURSIVE sp(node, dist) USING KEY (node, min(dist)) AS (SELECT src, 0 UNION SELECT w.b, sp.dist + w.c FROM sp JOIN w ON w.a = sp.node) SELECT * FROM sp; SELECT * FROM sssp(1) ORDER BY node;", cmp15=False)
case("M13 CREATE RECURSIVE VIEW", "CREATE RECURSIVE VIEW nums(n) AS VALUES (1) UNION ALL SELECT n+1 FROM nums WHERE n < 4; SELECT * FROM nums;")
case("M14 SQL variables", "SET VARIABLE depth = 3; WITH RECURSIVE t(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM t WHERE n < getvariable('depth')) SELECT list(n) FROM t;")
