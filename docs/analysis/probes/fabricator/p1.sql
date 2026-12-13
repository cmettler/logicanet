SELECT version() AS duckdb, fabricator_version() AS fab;
CREATE TABLE t AS SELECT range AS id, range % 5 AS g FROM range(100);
SELECT count(*) FROM fluid_replacement_query('SELECT * FROM t WHERE g = {{ g }}', params := {'g': 3});
EXPLAIN SELECT id FROM fluid_replacement_query('SELECT * FROM t WHERE g = {{ g }}', params := {'g': 3});
SELECT function_name, function_type, parameters FROM duckdb_functions() WHERE function_name IN ('fluid_replacement_query','fluid_query','fluid_render','fabricator_scan','fabricator_host_exec') ORDER BY 1;
