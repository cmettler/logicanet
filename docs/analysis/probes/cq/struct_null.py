"""Is the equality that record destructuring leaves behind, r = {a: r.a, b: r.b}, always true in DuckDB?

  python -X utf8 -B struct_null.py            (python duckdb, 1.5.2)
The same statements on the 2.0.1 CLI:
  D:/repos/fabricator-extension/build/release-v2/duckdb.exe -no-agent -c "<statement>"
"""
import duckdb
c = duckdb.connect()
print('duckdb', duckdb.__version__)
print('{a: NULL} = {a: NULL}, NULL = NULL:',
      c.sql("select {a: NULL::int} = {a: NULL::int}, NULL::int = NULL::int").fetchall())
print('record with a NULL field kept:',
      c.sql("select count(*) from (select {a: NULL::int, b: 1} as r) t where t.r = {a: t.r.a, b: t.r.b}").fetchall())
print('NULL record kept:',
      c.sql("select count(*) from (select NULL::struct(a int, b int) as r) t "
            "where t.r = {a: t.r.a, b: t.r.b}").fetchall())
