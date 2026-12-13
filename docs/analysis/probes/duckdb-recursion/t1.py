import duckdb, sys, time
con = duckdb.connect()
con.execute("CREATE TABLE e(a INT, b INT); INSERT INTO e VALUES (1,2),(2,3),(3,4),(4,1),(4,5),(5,6),(6,7),(7,8),(8,9),(9,10)")
def q(name, sql, show=True, n=20):
    try:
        t=time.time()
        r = con.execute(sql).fetchall()
        dt=time.time()-t
        print(f"[OK] {name}: {len(r)} rows ({dt:.3f}s)" + (f" -> {r[:n]}" if show else ""))
    except Exception as ex:
        print(f"[ERR] {name}: {type(ex).__name__}: {str(ex).splitlines()[0][:300]}")
print(duckdb.__version__)
# 1 linear TC UNION
q("linear TC union", "WITH RECURSIVE tc(a,b) AS (SELECT a,b FROM e UNION SELECT tc.a, e.b FROM tc JOIN e ON tc.b=e.a) SELECT count(*) FROM tc")
q("linear TC union all (cyclic, bounded by depth)", "WITH RECURSIVE tc(a,b,d) AS (SELECT a,b,1 FROM e UNION ALL SELECT tc.a, e.b, d+1 FROM tc JOIN e ON tc.b=e.a WHERE d<8) SELECT count(*), count(DISTINCT (a,b)), max(d) FROM tc")
# non-linear: two refs to working table
q("nonlinear 2x self ref", "WITH RECURSIVE tc(a,b) AS (SELECT a,b FROM e UNION SELECT x.a, y.b FROM tc x JOIN tc y ON x.b=y.a) SELECT count(*) FROM tc")
q("nonlinear recurring x recurring", "WITH RECURSIVE tc(a,b) AS (SELECT a,b FROM e UNION SELECT x.a, y.b FROM recurring.tc x JOIN recurring.tc y ON x.b=y.a) SELECT count(*) FROM tc")
q("nonlinear seminaive delta x recurring", "WITH RECURSIVE tc(a,b) AS (SELECT a,b FROM e UNION SELECT x.a, y.b FROM tc x JOIN recurring.tc y ON x.b=y.a UNION SELECT x.a, y.b FROM recurring.tc x JOIN tc y ON x.b=y.a) SELECT count(*) FROM tc")
q("nonlinear seminaive (OR-join)", "WITH RECURSIVE tc(a,b) AS (SELECT a,b FROM e UNION (SELECT x.a, y.b FROM tc x JOIN recurring.tc y ON x.b=y.a UNION ALL SELECT x.a, y.b FROM recurring.tc x JOIN tc y ON x.b=y.a)) SELECT count(*) FROM tc")
q("reference closure", "WITH RECURSIVE tc(a,b) AS (SELECT a,b FROM e UNION SELECT tc.a, e.b FROM tc JOIN e ON tc.b=e.a) SELECT count(*) FROM tc")
# recurring in UNION ALL
q("recurring with UNION ALL", "WITH RECURSIVE t(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM t WHERE n < (SELECT count(*) FROM recurring.t) + 3 AND n<10) SELECT * FROM t")
# what does recurring contain in non-key case
q("recurring contents per iteration", "WITH RECURSIVE t(it, n, seen) AS (SELECT 0, 1, 0 UNION ALL SELECT it+1, n+1, (SELECT count(*) FROM recurring.t) FROM t WHERE it < 4) SELECT * FROM t")
# aggregates in recursive part
q("aggregate in recursive part", "WITH RECURSIVE t(n) AS (SELECT 1 UNION ALL SELECT max(n)+1 FROM t HAVING max(n) < 5) SELECT * FROM t")
q("group by in recursive part", "WITH RECURSIVE t(k,n) AS (SELECT 1,1 UNION ALL SELECT k, sum(n)+1 FROM t GROUP BY k HAVING sum(n)<20) SELECT * FROM t")
q("window in recursive part", "WITH RECURSIVE t(n,r) AS (SELECT 1,1 UNION ALL SELECT n+1, row_number() OVER () FROM t WHERE n<5) SELECT * FROM t")
q("distinct in recursive part", "WITH RECURSIVE t(n) AS (SELECT 1 UNION ALL SELECT DISTINCT n+1 FROM t, range(3) WHERE n<5) SELECT * FROM t")
q("NOT EXISTS on working table", "WITH RECURSIVE tc(a,b) AS (SELECT a,b FROM e UNION SELECT tc.a, e.b FROM tc JOIN e ON tc.b=e.a WHERE NOT EXISTS (SELECT 1 FROM tc t2 WHERE t2.a=tc.a AND t2.b=e.b)) SELECT count(*) FROM tc")
q("NOT EXISTS on recurring (semi-naive dedup)", "WITH RECURSIVE tc(a,b) AS (SELECT a,b FROM e UNION ALL SELECT DISTINCT tc.a, e.b FROM tc JOIN e ON tc.b=e.a WHERE NOT EXISTS (SELECT 1 FROM recurring.tc t2 WHERE t2.a=tc.a AND t2.b=e.b)) SELECT count(*), count(DISTINCT (a,b)) FROM tc")
q("LEFT JOIN with CTE on right", "WITH RECURSIVE t(n) AS (SELECT 1 UNION ALL SELECT r.range::INT FROM range(1,5) r LEFT JOIN t ON t.n = r.range WHERE t.n IS NOT NULL AND r.range < 5) SELECT * FROM t")
q("LEFT JOIN with CTE on left", "WITH RECURSIVE t(n) AS (SELECT 1 UNION ALL SELECT t.n+1 FROM t LEFT JOIN e ON e.a=t.n WHERE t.n<5) SELECT * FROM t")
q("scalar subquery on CTE", "WITH RECURSIVE t(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM t WHERE n < (SELECT 5)) SELECT * FROM t")
q("IN subquery on CTE", "WITH RECURSIVE t(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM t WHERE n+1 NOT IN (SELECT n FROM t) AND n<5) SELECT * FROM t")
q("ORDER BY LIMIT in recursive part", "WITH RECURSIVE t(n) AS (SELECT 1 UNION ALL (SELECT n+1 FROM t WHERE n<5 ORDER BY n LIMIT 1)) SELECT * FROM t")
# moved to separate test
