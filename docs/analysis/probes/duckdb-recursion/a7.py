import sys; sys.path.insert(0, r"<scratchpad>\rec")
from h import run2
G = "SET threads=8; CREATE TABLE g AS SELECT DISTINCT (hash(i) % 1500)::INT a, (hash(i*7+1) % 1500)::INT b FROM range(2400) r(i);"
cases = {
 "linear TC, plain UNION": "WITH RECURSIVE tc(a,b) AS (SELECT a,b FROM g UNION SELECT tc.a, g.b FROM tc JOIN g ON tc.b=g.a) SELECT count(*) FROM tc;",
 "linear TC, USING KEY (a,b) UNION": "WITH RECURSIVE tc(a,b) USING KEY (a,b) AS (SELECT a,b FROM g UNION SELECT tc.a, g.b FROM tc JOIN g ON tc.b=g.a) SELECT count(*) FROM tc;",
 "non-linear TC, semi-naive (delta x recurring + recurring x delta)": "WITH RECURSIVE tc(a,b) AS (SELECT a,b FROM g UNION (SELECT x.a, y.b FROM tc x JOIN recurring.tc y ON x.b=y.a UNION ALL SELECT x.a, y.b FROM recurring.tc x JOIN tc y ON x.b=y.a)) SELECT count(*) FROM tc;",
 "non-linear TC, naive (recurring x recurring)": "WITH RECURSIVE tc(a,b) AS (SELECT a,b FROM g UNION SELECT x.a, y.b FROM recurring.tc x JOIN recurring.tc y ON x.b=y.a) SELECT count(*) FROM tc;",
 "linear TC, Logica-style unrolled 8 steps (non-recursive CTE chain, UNION per step)": "WITH s0 AS (SELECT a,b FROM g), " + ", ".join(f"s{i} AS (SELECT a,b FROM s{i-1} UNION SELECT s{i-1}.a, g.b FROM s{i-1} JOIN g ON s{i-1}.b=g.a)" for i in range(1,9)) + " SELECT count(*) FROM s8;",
 "linear TC, recursive UNION ALL + depth<8 then DISTINCT": "WITH RECURSIVE tc(a,b,d) AS (SELECT a,b,0 FROM g UNION SELECT tc.a, g.b, d+1 FROM tc JOIN g ON tc.b=g.a WHERE d<8) SELECT count(DISTINCT (a,b)) FROM tc;",
}
print(run2(G+"SELECT count(*), count(DISTINCT a) FROM g;")[2].replace("\n"," ; "))
for name, sql in cases.items():
    best = None; out=None
    for _ in range(2):
        st, dt, o = run2(G + sql, timeout=120)
        if st != "OK": out = (st, o); break
        best = dt if best is None else min(best, dt); out = o
    print(f"{name}: {st} best {best if best is None else round(best,2)}s -> {str(out).replace(chr(10),' ; ')[:200]}")
    sys.stdout.flush()
