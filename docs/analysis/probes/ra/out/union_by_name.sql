-- positional (what the reference prints) against BY NAME
SELECT * FROM (SELECT 1 AS a, 20 AS b UNION ALL SELECT 30 AS b, 4 AS a) AS UNUSED_TABLE_NAME ORDER BY a;
SELECT * FROM (SELECT 1 AS a, 20 AS b UNION ALL BY NAME SELECT 30 AS b, 4 AS a) AS UNUSED_TABLE_NAME ORDER BY a;
-- a global aggregate over nothing is one row; a grouped one is none
SELECT sum(x) AS s FROM (SELECT 1 AS x WHERE 1 = 0);
SELECT count(*) AS groups FROM (SELECT x, sum(x) FROM (SELECT 1 AS x WHERE 1 = 0) GROUP BY x);
-- bag equality by sorted lists: NULL for the empty relation
SELECT (SELECT array_agg(x ORDER BY x) FROM (SELECT 1 AS x WHERE 1 = 0)) = (SELECT array_agg(x ORDER BY x) FROM (SELECT 1 AS x WHERE 1 = 0)) AS empty_equals_empty;
-- ORDER BY inside a CTE without LIMIT does not order the outer query; with LIMIT it selects rows
WITH t AS (SELECT x FROM range(5) r(x) ORDER BY x DESC LIMIT 2) SELECT sum(x) FROM t;
