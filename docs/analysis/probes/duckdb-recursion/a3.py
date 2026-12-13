import sys; sys.path.insert(0, r"<scratchpad>\rec")
from h import case
case("A1.12b GROUP BY over working table (terminating)", "WITH RECURSIVE t(k,n) AS (SELECT k, 1 FROM range(4) r(k) UNION ALL SELECT k//2, sum(n) FROM t WHERE k>0 GROUP BY k//2) SELECT * FROM t ORDER BY ALL;")
# USING KEY semantics
case("K1 UNION ALL: working table = raw candidate rows of last iteration (duplicates per key kept?)", "WITH RECURSIVE t(k, v, it) USING KEY (k) AS (SELECT 1, 0, 0 UNION ALL SELECT k, v + d, it+1 FROM t, (VALUES (1),(2)) x(d) WHERE it < 3) SELECT * FROM t;")
case("K1b same but count rows produced per iteration via sum over working table", "WITH RECURSIVE t(k, v, it, n) USING KEY (k, sum(n) AS n) AS (SELECT 1, 0, 0, 1 UNION ALL SELECT k, v + d, it+1, 1 FROM t, (VALUES (1),(2)) x(d) WHERE it < 3) SELECT * FROM t;")
case("K2 UNION: working table = finalized changed keys only", "WITH RECURSIVE t(k, v, it, n) USING KEY (k, sum(n) AS n) AS (SELECT 1, 0, 0, 1 UNION SELECT k, v + d, it+1, 1 FROM t, (VALUES (1),(2)) x(d) WHERE it < 3) SELECT * FROM t;")
case("K3 UNION: reproducing same value terminates (convergence)", "WITH RECURSIVE t(k, v) USING KEY (k) AS (VALUES (1, 0) UNION SELECT k, v FROM t) TABLE t;")
case("K3b UNION ALL: reproducing same value -> infinite (needs explicit stop)", "WITH RECURSIVE t(k, v) USING KEY (k) AS (VALUES (1, 0) UNION ALL SELECT k, v FROM t) TABLE t;", timeout=8)
SP = """WITH RECURSIVE sp(node, dist) USING KEY (node, min(dist)) AS (
  SELECT 1, 0
  UNION
  SELECT w.b, sp.dist + w.c FROM sp JOIN w ON w.a = sp.node
) SELECT * FROM sp ORDER BY node;"""
case("K4 single-source shortest path Min= on CYCLIC weighted graph, USING KEY UNION (2.0.1 semantics)", SP)
case("K4b same with UNION ALL (raw frontier; cyclic -> non-terminating?)", SP.replace("UNION\n", "UNION ALL\n"), timeout=8)
case("K4c UNION ALL + recurring improvement filter (1.5-style SSSP)", """WITH RECURSIVE sp(node, dist) USING KEY (node) AS (
  SELECT 1, 0
  UNION ALL
  SELECT w.b, min(sp.dist + w.c) FROM sp JOIN w ON w.a = sp.node
  LEFT JOIN recurring.sp r ON r.node = w.b
  GROUP BY w.b, r.dist HAVING r.dist IS NULL OR min(sp.dist + w.c) < r.dist
) SELECT * FROM sp ORDER BY node;""")
APSP = """WITH RECURSIVE d(x, y, l) USING KEY (x, y, min(l)) AS (
  SELECT a, b, c FROM w
  UNION
  SELECT d.x, w.b, d.l + w.c FROM d JOIN w ON w.a = d.y
) SELECT count(*), sum(l) FROM d;"""
case("K5 all-pairs shortest path D(x,y) Min= (linear), USING KEY UNION", APSP)
case("K6 all-pairs SP non-linear D(x,z) Min= D(x,y)+D(y,z) via recurring", """WITH RECURSIVE d(x, y, l) USING KEY (x, y, min(l)) AS (
  SELECT a, b, c FROM w
  UNION
  (SELECT d.x, r.y, d.l + r.l FROM d JOIN recurring.d r ON r.x = d.y
   UNION ALL
   SELECT r.x, d.y, r.l + d.l FROM recurring.d r JOIN d ON d.x = r.y)
) SELECT count(*), sum(l) FROM d;""")
case("K7 reference APSP via plain UNION + depth bound then min", """WITH RECURSIVE p(x,y,l,dep) AS (SELECT a,b,c,1 FROM w UNION ALL SELECT p.x, w.b, p.l+w.c, dep+1 FROM p JOIN w ON w.a=p.y WHERE dep < 8)
SELECT count(*), sum(l) FROM (SELECT x,y,min(l) l FROM p GROUP BY ALL);""")
case("K8 Max= on cyclic graph (diverges: longest path) with UNION -> needs bound", """WITH RECURSIVE d(x, l) USING KEY (x, max(l)) AS (SELECT 1, 0 UNION SELECT w.b, d.l + w.c FROM d JOIN w ON w.a=d.x) SELECT * FROM d ORDER BY x;""", timeout=8)
case("K8b Max= with value cap", """WITH RECURSIVE d(x, l) USING KEY (x, max(l)) AS (SELECT 1, 0 UNION SELECT w.b, d.l + w.c FROM d JOIN w ON w.a=d.x WHERE d.l + w.c <= 60) SELECT * FROM d ORDER BY x;""")
case("K9 Sum= in recursion (USING KEY sum accumulates across epochs!)", """WITH RECURSIVE r(x, s) USING KEY (x, sum(s)) AS (SELECT 1, 1 UNION SELECT e.b, r.s FROM r JOIN e ON e.a=r.x WHERE e.b > r.x) SELECT * FROM r ORDER BY x;""")
case("K10 Count= / list accumulation", """WITH RECURSIVE r(x, l) USING KEY (x, list(l)) AS (SELECT 1, 0 UNION SELECT e.b, len(r.l) FROM r JOIN e ON e.a=r.x WHERE e.b > r.x) SELECT * FROM r ORDER BY x;""")
case("K11 recurring snapshot frozen within epoch", "WITH RECURSIVE t(k, v) USING KEY (k) AS (SELECT 1, 0 UNION ALL SELECT n.k, r.v + 1 FROM t n JOIN recurring.t r USING (k) WHERE n.v < 3) SELECT k, v FROM t;")
case("K12 recurring-only recursion (no working-table ref), UNION", "WITH RECURSIVE t(k, v) USING KEY (k) AS (SELECT 1, 10 UNION SELECT k, v-1 FROM recurring.t WHERE v > 0) SELECT * FROM t;")
case("K13 iteration counter as separate key (global loop state)", """WITH RECURSIVE s(id, it, x) USING KEY (id) AS (SELECT 0, 0, 1.0::DOUBLE UNION ALL SELECT id, it+1, x/2 + 1/x FROM s WHERE it < 8 AND abs(x*x - 2) > 1e-12) SELECT * FROM s;""")
case("K14 data-dependent stop: PageRank-like until delta < eps (UNION ALL + condition)", """WITH RECURSIVE pr(n, r, it, chg) USING KEY (n) AS (
 SELECT DISTINCT a, 1.0/6, 0, 1.0 FROM w
 UNION ALL
 SELECT w.b, 0.15/6 + 0.85*sum(pr.r / od.deg), max(pr.it)+1, abs(0.15/6 + 0.85*sum(pr.r/od.deg) - any_value(old.r))
 FROM recurring.pr pr JOIN w ON w.a = pr.n JOIN (SELECT a, count(*) deg FROM w GROUP BY a) od ON od.a = pr.n
 JOIN recurring.pr old ON old.n = w.b
 WHERE (SELECT max(chg) FROM recurring.pr) > 1e-9 AND pr.it < 200
 GROUP BY w.b
) SELECT max(it), round(sum(r),6) FROM pr;""")
case("K15 key with LIST/STRUCT key type", "WITH RECURSIVE t(k, v) USING KEY (k) AS (SELECT [1,2], {'a':1} UNION SELECT k, {'a': v.a+1} FROM t WHERE v.a < 3) SELECT * FROM t;")
case("K16 USING KEY aggregate with ORDER BY rejected", "WITH RECURSIVE t(k, v) USING KEY (k, list(v ORDER BY v)) AS (SELECT 1, 1 UNION SELECT k, v+1 FROM t WHERE v<3) SELECT * FROM t;")
case("K17 USING KEY + aggregate argument expression (min(abs(v)) AS v)", "WITH RECURSIVE t(k, v) USING KEY (k, min(abs(v)) AS v) AS (VALUES (1, -5) UNION SELECT k + 1, -v FROM t WHERE k < 2) TABLE t;")
case("K18 USING KEY with arg_min (shortest path + predecessor)", """WITH RECURSIVE sp(node, via, dist) USING KEY (node, arg_min(via, dist) AS via, min(dist)) AS (
  SELECT 1, 1, 0 UNION SELECT w.b, sp.node, sp.dist + w.c FROM sp JOIN w ON w.a = sp.node) SELECT * FROM sp ORDER BY node;""")
case("K19 USING KEY delete/retract not possible: key stays once inserted", "WITH RECURSIVE t(k, alive) USING KEY (k) AS (SELECT 1, true UNION SELECT k, false FROM t WHERE alive) SELECT * FROM t;")
case("K20 mutual recursion inside USING KEY via tag in key", """WITH RECURSIVE m(pred, x, d) USING KEY (pred, x, min(d)) AS (
  SELECT 'A', 1, 0
  UNION
  SELECT CASE WHEN pred='A' THEN 'B' ELSE 'A' END, w.b, d + w.c FROM m JOIN w ON w.a = m.x
) SELECT pred, count(*), min(d) FROM m GROUP BY pred ORDER BY pred;""")
