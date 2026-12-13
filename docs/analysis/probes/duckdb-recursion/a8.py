import sys; sys.path.insert(0, r"<scratchpad>\rec")
from h import case
PR = """WITH RECURSIVE
edges(here, there) AS (VALUES (0, 3), (0, 1), (1, 0), (1, 2), (3, 4), (2, 3), (4, 0)),
nodes(node) AS (SELECT here FROM edges UNION SELECT there FROM edges),
deg(here, there, outgoing) AS (SELECT here, there, count(*) OVER (PARTITION BY here) FROM edges),
pr(node, rank, iter) USING KEY (node, max(iter) AS iter) AS (
  SELECT node, round(1.0/5, 9)::DOUBLE, 0 FROM nodes
  UNION
  SELECT e.there, round(0.1/5 + 0.9 * sum(c.rank / e.outgoing), 9)::DOUBLE, max(c.iter) + 1
  FROM recurring.pr c JOIN deg e ON c.node = e.here
  WHERE (SELECT max(iter) FROM recurring.pr) < 1000
  GROUP BY e.there
) SELECT max(iter), round(sum(rank), 6), count(*) FROM pr;"""
case("R1 Logica-style replacement iteration (PageRank, Sum over previous state), USING KEY UNION: stops when no rank changes", PR.replace("USING KEY (node, max(iter) AS iter)", "USING KEY (node)"), cmp15=False)
case("R1b same but iter is part of payload -> always changes -> runs to cap", PR.replace("USING KEY (node, max(iter) AS iter)", "USING KEY (node)").replace("round(0.1/5 + 0.9 * sum(c.rank / e.outgoing), 9)", "round(0.1/5 + 0.9 * sum(c.rank / e.outgoing), 9)"), cmp15=False)
case("R2 exact Logica depth-N emulation: USING KEY (a,b,min(d)) UNION + d<N (BFS epochs)", "SET threads=8; CREATE TABLE g AS SELECT DISTINCT (hash(i) % 1500)::INT a, (hash(i*7+1) % 1500)::INT b FROM range(2400) r(i); WITH RECURSIVE tc(a,b,d) USING KEY (a,b,min(d)) AS (SELECT a,b,0 FROM g UNION SELECT tc.a, g.b, tc.d+1 FROM tc JOIN g ON tc.b=g.a WHERE tc.d<8) SELECT count(*) FROM tc;", cmp15=False)
GOL = """WITH RECURSIVE cells(x, y, alive, gen) USING KEY (x, y) AS (
  SELECT x, y, (x = 1) AS alive, 0 FROM range(3) a(x), range(3) b(y)
  UNION ALL
  SELECT c.x, c.y,
    CASE count(*) FILTER (WHERE n.alive AND (n.x, n.y) <> (c.x, c.y)) WHEN 3 THEN true WHEN 2 THEN c.alive ELSE false END,
    c.gen + 1
  FROM recurring.cells c JOIN recurring.cells n ON abs(n.x - c.x) <= 1 AND abs(n.y - c.y) <= 1
  WHERE c.gen < 5
  GROUP BY c.x, c.y, c.alive, c.gen
) SELECT max(gen), string_agg(x || ',' || y, ' ' ORDER BY x, y) FILTER (WHERE alive) FROM cells;"""
case("R3 non-monotone iteration (blinker, negation-like 'dies'), USING KEY UNION ALL + gen cap", GOL, cmp15=True)
case("R3b same in plain UNION ALL with generation column (pre-1.3 style)", """WITH RECURSIVE cells(x, y, alive, gen) AS (
  SELECT x, y, (x = 1) AS alive, 0 FROM range(3) a(x), range(3) b(y)
  UNION ALL
  SELECT c.x, c.y,
    CASE count(*) FILTER (WHERE n.alive AND (n.x, n.y) <> (c.x, c.y)) WHEN 3 THEN true WHEN 2 THEN c.alive ELSE false END,
    c.gen + 1
  FROM cells c JOIN cells n ON abs(n.x - c.x) <= 1 AND abs(n.y - c.y) <= 1
  WHERE c.gen < 5
  GROUP BY c.x, c.y, c.alive, c.gen
) SELECT max(gen), string_agg(x || ',' || y, ' ' ORDER BY x, y) FILTER (WHERE alive AND gen = 5) FROM cells;""", cmp15=True)
case("R4 stop signal: stop when a row satisfying condition exists in previous state (Logica stop=)", """WITH RECURSIVE s(it, k, x) AS (
  SELECT 0, i, i FROM range(4) t(i)
  UNION ALL
  SELECT it+1, k, x*2 FROM s WHERE it < 100 AND NOT EXISTS (SELECT 1 FROM s s2 WHERE s2.x >= 40)
) SELECT max(it), max(x) FROM s;""")
