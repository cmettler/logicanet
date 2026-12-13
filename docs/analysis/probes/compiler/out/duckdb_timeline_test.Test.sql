-- Initializing DuckDB environment.
create schema if not exists logica_home;
-- Empty record, has to have a field by DuckDB syntax.
drop type if exists logicarecord893574736 cascade; create type logicarecord893574736 as struct(nirvana numeric);
create sequence if not exists eternal_logical_sequence;

LOAD 'timeline.duckdb_extension';

-- Logica type: logicarecord481217614
drop type if exists logicarecord481217614 cascade; create type logicarecord481217614 as struct(r logicarecord893574736);

-- Logica type: logicarecord383307722
drop type if exists logicarecord383307722 cascade; create type logicarecord383307722 as struct(a timestamp);

-- Logica type: logicarecord884343024
drop type if exists logicarecord884343024 cascade; create type logicarecord884343024 as struct(arg double, value double);

-- Logica type: logicarecord519939597
drop type if exists logicarecord519939597 cascade; create type logicarecord519939597 as struct(args text[], predicate text);

-- Logica type: logicarecord748974837
drop type if exists logicarecord748974837 cascade; create type logicarecord748974837 as struct(x logicarecord884343024[]);

-- Logica type: logicarecord376779393
drop type if exists logicarecord376779393 cascade; create type logicarecord376779393 as struct(a logicarecord884343024[]);

-- Logica type: logicarecord943788025
drop type if exists logicarecord943788025 cascade; create type logicarecord943788025 as struct(model logicarecord519939597[], model_id double);

-- Logica type: logicarecord222331601
drop type if exists logicarecord222331601 cascade; create type logicarecord222331601 as struct(a logicarecord884343024[], b logicarecord884343024[]);
WITH t_0_T AS (SELECT * FROM (
  
    SELECT
      E'A' AS col0,
      [{arg: 1, value: 3}, {arg: 7, value: 10}, {arg: 13, value: 14}, {arg: 17, value: 19}]::logicarecord884343024[] AS logica_value
   UNION ALL
  
    SELECT
      E'B' AS col0,
      [{arg: 2, value: 4}, {arg: 15, value: 18}]::logicarecord884343024[] AS logica_value
   UNION ALL
  
    SELECT
      E'u' AS col0,
      TimelineUnion([{arg: 1, value: 3}, {arg: 7, value: 10}, {arg: 13, value: 14}, {arg: 17, value: 19}]::logicarecord884343024[], [{arg: 2, value: 4}, {arg: 15, value: 18}]::logicarecord884343024[]) AS logica_value
   UNION ALL
  
    SELECT
      E'i' AS col0,
      TimelineIntersect([{arg: 1, value: 3}, {arg: 7, value: 10}, {arg: 13, value: 14}, {arg: 17, value: 19}]::logicarecord884343024[], [{arg: 2, value: 4}, {arg: 15, value: 18}]::logicarecord884343024[]) AS logica_value
   UNION ALL
  
    SELECT
      E'a' AS col0,
      (SELECT
      TimelineUnionAgg((CASE WHEN x_158.unnested_pod = 0 THEN x_157.unnested_pod.x ELSE NULL END)) AS logica_value
    FROM
      (select unnest([{x: [{arg: 1, value: 2}]::logicarecord884343024[]}, {x: [{arg: 3, value: 4}]::logicarecord884343024[]}, {x: [{arg: 2, value: 3}]::logicarecord884343024[]}]::logicarecord748974837[]) as unnested_pod) as x_157, (select unnest([0]::double[]) as unnested_pod) as x_158
    WHERE
      ({x: x_157.unnested_pod.x} = x_157.unnested_pod)) AS logica_value
   UNION ALL
  
    SELECT
      E'I' AS col0,
      (SELECT
      TimelineIntersectAgg((CASE WHEN x_184.unnested_pod = 0 THEN x_183.unnested_pod.x ELSE NULL END)) AS logica_value
    FROM
      (select unnest([{x: [{arg: 1, value: 5}]::logicarecord884343024[]}, {x: [{arg: 3, value: 10}]::logicarecord884343024[]}]::logicarecord748974837[]) as unnested_pod) as x_183, (select unnest([0]::double[]) as unnested_pod) as x_184
    WHERE
      ({x: x_183.unnested_pod.x} = x_183.unnested_pod)) AS logica_value
  
) AS UNUSED_TABLE_NAME  )
SELECT
  T.col0 AS col0,
  TimelineRender(T.logica_value) AS logica_value
FROM
  t_0_T AS T ORDER BY col0;
