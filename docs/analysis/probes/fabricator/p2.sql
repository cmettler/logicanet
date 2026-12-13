SELECT * FROM fluid_replacement_query('SELECT {{ params.n }} AS n', params := {'n': 7});
SELECT * FROM fluid_replacement_query('SELECT 1 AS a WHERE 1 = 1');
SELECT 'a = b' AS s;
SELECT * FROM fluid_replacement_query('SELECT 2 AS a WHERE 1 = {{ params.g }}', params := {'g': 1});
