-- Initializing DuckDB environment.
create schema if not exists logica_home;
-- Empty record, has to have a field by DuckDB syntax.
drop type if exists logicarecord893574736 cascade; create type logicarecord893574736 as struct(nirvana numeric);
create sequence if not exists eternal_logical_sequence;


-- Logica type: logicarecord481217614
drop type if exists logicarecord481217614 cascade; create type logicarecord481217614 as struct(r logicarecord893574736);

-- Logica type: logicarecord383307722
drop type if exists logicarecord383307722 cascade; create type logicarecord383307722 as struct(a timestamp);

-- Logica type: logicarecord884343024
drop type if exists logicarecord884343024 cascade; create type logicarecord884343024 as struct(arg double, value double);

-- Logica type: logicarecord519939597
drop type if exists logicarecord519939597 cascade; create type logicarecord519939597 as struct(args text[], predicate text);

-- Logica type: logicarecord943788025
drop type if exists logicarecord943788025 cascade; create type logicarecord943788025 as struct(model logicarecord519939597[], model_id double);
WITH t_1_T AS (SELECT * FROM (
  
    SELECT
      1 AS col0
   UNION ALL
  
    SELECT
      2 AS col0
   UNION ALL
  
    SELECT
      3 AS col0
   UNION ALL
  
    SELECT
      4 AS col0
  
) AS UNUSED_TABLE_NAME  ),
t_2_R AS (SELECT
  t_3_T.col0 AS col0,
  CASE WHEN ((t_3_T.col0 = 2) OR (t_3_T.col0 = 3)) THEN [t_3_T.col0]::double[] ELSE []::double[] END AS col1
FROM
  t_1_T AS t_3_T),
t_0_P2 AS (SELECT
  T.col0 AS col0,
  ARRAY_AGG(x_9.unnested_pod order by x_9.unnested_pod) AS col1
FROM
  t_1_T AS T, t_2_R AS R, (select unnest([1, 2, 3, 4]::double[]) as unnested_pod) as x_9
WHERE
  ((SELECT
    MIN((CASE WHEN x_25.unnested_pod = 0 THEN 1 ELSE NULL END)) AS logica_value
  FROM
    (select unnest(R.col1) as unnested_pod) as x_24, (select unnest([0]::double[]) as unnested_pod) as x_25
  WHERE
    (x_9.unnested_pod = x_24.unnested_pod)) IS NULL) AND
  (R.col0 = T.col0)
GROUP BY T.col0)
SELECT * FROM (
  
    SELECT
      E'test1' AS col0,
      T.col0 AS col1,
      (SELECT
      ARRAY_AGG((CASE WHEN x_11.unnested_pod = 0 THEN {arg: T.col0, value: T.col0} ELSE NULL END).value order by (CASE WHEN x_11.unnested_pod = 0 THEN {arg: T.col0, value: T.col0} ELSE NULL END).arg) AS logica_value
    FROM
      (select unnest([0]::double[]) as unnested_pod) as x_11) AS col2
    FROM
      t_1_T AS T
   UNION ALL
  
    SELECT
      E'test2' AS col0,
      P2.col0 AS col1,
      P2.col1 AS col2
    FROM
      t_0_P2 AS P2
  
) AS UNUSED_TABLE_NAME  ORDER BY col0, col1 ;
