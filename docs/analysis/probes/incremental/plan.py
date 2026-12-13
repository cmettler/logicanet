import duckdb
con = duckdb.connect()
con.execute("CREATE TABLE edge(col0 INT, col1 INT)")
con.execute("PRAGMA explain_output='optimized_only'")
q = """
SELECT Edge.col0 AS col0 FROM edge AS Edge
WHERE ((SELECT MIN((CASE WHEN x_7.unnested_pod = 0 THEN 1 ELSE NULL END)) AS logica_value
  FROM edge AS t_1_Edge, (select unnest([0]::double[]) as unnested_pod) as x_7
  WHERE (t_1_Edge.col0 = Edge.col1)) IS NULL)
"""
for r in con.execute("EXPLAIN " + q).fetchall(): print(r[1])
