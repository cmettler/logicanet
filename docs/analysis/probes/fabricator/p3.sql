CREATE TABLE t AS SELECT range AS id, range % 5 AS g FROM range(100);
SELECT count(*) FROM fluid_replacement_query('SELECT * FROM t WHERE g = {{ params.g }}', params := {'g': 3});
EXPLAIN SELECT id FROM fluid_replacement_query('SELECT * FROM t WHERE g = {{ params.g }}', params := {'g': 3});
-- non-constant argument
CREATE TABLE tpl AS SELECT 'SELECT 1 AS x' AS s;
SELECT * FROM tpl, fluid_replacement_query(tpl.s);
-- built-in query() over a fabricator scalar (volatile)
SELECT * FROM query(fluid_render('SELECT 42 AS x', NULL));
-- generator returning two statements
SELECT * FROM fluid_replacement_query('SELECT 1; SELECT 2');
