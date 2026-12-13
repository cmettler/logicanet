SELECT Error("This program requires iteration via Concertina engine.");
-- Initializing DuckDB environment.
create schema if not exists logica_home;
-- Empty record, has to have a field by DuckDB syntax.
drop type if exists logicarecord893574736 cascade; create type logicarecord893574736 as struct(nirvana numeric);
create sequence if not exists eternal_logical_sequence;


-- Logica type: logicarecord481217614
drop type if exists logicarecord481217614 cascade; create type logicarecord481217614 as struct(r logicarecord893574736);

-- Logica type: logicarecord383307722
drop type if exists logicarecord383307722 cascade; create type logicarecord383307722 as struct(a timestamp);

-- Logica type: logicarecord605846997
drop type if exists logicarecord605846997 cascade; create type logicarecord605846997 as struct(d double, y double);

-- Logica type: logicarecord519939597
drop type if exists logicarecord519939597 cascade; create type logicarecord519939597 as struct(args text[], predicate text);

-- Logica type: logicarecord428993633
drop type if exists logicarecord428993633 cascade; create type logicarecord428993633 as struct(arg double, value logicarecord605846997);

-- Logica type: logicarecord943788025
drop type if exists logicarecord943788025 cascade; create type logicarecord943788025 as struct(model logicarecord519939597[], model_id double);
CREATE OR REPLACE TABLE logica_home.Distance_portal AS SELECT
  0 AS col0,
  0 AS col1,
  0 AS logica_value
FROM
  (SELECT 'singleton' as s) as unused_singleton
WHERE
  (1 = 0);

-- Interacting with table logica_home.Distance_portal

CREATE OR REPLACE TABLE logica_home.Distance_portal AS WITH t_10_Edge AS (SELECT * FROM (
  
    SELECT
      1 AS col0,
      2 AS col1
   UNION ALL
  
    SELECT
      2 AS col0,
      3 AS col1
   UNION ALL
  
    SELECT
      3 AS col0,
      4 AS col1
   UNION ALL
  
    SELECT
      4 AS col0,
      5 AS col1
   UNION ALL
  
    SELECT
      6 AS col0,
      7 AS col1
   UNION ALL
  
    SELECT
      7 AS col0,
      8 AS col1
   UNION ALL
  
    SELECT
      9 AS col0,
      10 AS col1
   UNION ALL
  
    SELECT
      10 AS col0,
      11 AS col1
   UNION ALL
  
    SELECT
      9 AS col0,
      11 AS col1
  
) AS UNUSED_TABLE_NAME  ),
t_5_Distance_MultBodyAggAux_f1 AS (SELECT * FROM (
  
    SELECT
      Distance_portal.col0 AS col0,
      Distance_portal.col0 AS col1,
      0 AS logica_value
    FROM
      logica_home.Distance_portal AS Distance_portal
   UNION ALL
  
    SELECT
      t_7_Distance_portal.col0 AS col0,
      t_8_Distance_portal.col1 AS col1,
      ((t_7_Distance_portal.logica_value) + (t_8_Distance_portal.logica_value)) AS logica_value
    FROM
      logica_home.Distance_portal AS t_7_Distance_portal, logica_home.Distance_portal AS t_8_Distance_portal
    WHERE
      (t_8_Distance_portal.col0 = t_7_Distance_portal.col1)
   UNION ALL
  
    SELECT
      t_9_Distance_portal.col1 AS col0,
      t_9_Distance_portal.col0 AS col1,
      t_9_Distance_portal.logica_value AS logica_value
    FROM
      logica_home.Distance_portal AS t_9_Distance_portal
   UNION ALL
  
    SELECT
      Edge.col0 AS col0,
      Edge.col1 AS col1,
      1 AS logica_value
    FROM
      t_10_Edge AS Edge
  
) AS UNUSED_TABLE_NAME  )
SELECT
  Distance_MultBodyAggAux_f1.col0 AS col0,
  Distance_MultBodyAggAux_f1.col1 AS col1,
  MIN(Distance_MultBodyAggAux_f1.logica_value) AS logica_value
FROM
  t_5_Distance_MultBodyAggAux_f1 AS Distance_MultBodyAggAux_f1
GROUP BY Distance_MultBodyAggAux_f1.col0, Distance_MultBodyAggAux_f1.col1;

-- Interacting with table logica_home.Distance_portal

WITH t_10_Edge AS (SELECT * FROM (
  
    SELECT
      1 AS col0,
      2 AS col1
   UNION ALL
  
    SELECT
      2 AS col0,
      3 AS col1
   UNION ALL
  
    SELECT
      3 AS col0,
      4 AS col1
   UNION ALL
  
    SELECT
      4 AS col0,
      5 AS col1
   UNION ALL
  
    SELECT
      6 AS col0,
      7 AS col1
   UNION ALL
  
    SELECT
      7 AS col0,
      8 AS col1
   UNION ALL
  
    SELECT
      9 AS col0,
      10 AS col1
   UNION ALL
  
    SELECT
      10 AS col0,
      11 AS col1
   UNION ALL
  
    SELECT
      9 AS col0,
      11 AS col1
  
) AS UNUSED_TABLE_NAME  ),
t_4_Distance_MultBodyAggAux_f2 AS (SELECT * FROM (
  
    SELECT
      Distance_diamond.col0 AS col0,
      Distance_diamond.col0 AS col1,
      0 AS logica_value
    FROM
      logica_home.Distance_portal AS Distance_diamond
   UNION ALL
  
    SELECT
      t_11_Distance_diamond.col0 AS col0,
      t_12_Distance_diamond.col1 AS col1,
      ((t_11_Distance_diamond.logica_value) + (t_12_Distance_diamond.logica_value)) AS logica_value
    FROM
      logica_home.Distance_portal AS t_11_Distance_diamond, logica_home.Distance_portal AS t_12_Distance_diamond
    WHERE
      (t_12_Distance_diamond.col0 = t_11_Distance_diamond.col1)
   UNION ALL
  
    SELECT
      t_13_Distance_diamond.col1 AS col0,
      t_13_Distance_diamond.col0 AS col1,
      t_13_Distance_diamond.logica_value AS logica_value
    FROM
      logica_home.Distance_portal AS t_13_Distance_diamond
   UNION ALL
  
    SELECT
      t_14_Edge.col0 AS col0,
      t_14_Edge.col1 AS col1,
      1 AS logica_value
    FROM
      t_10_Edge AS t_14_Edge
  
) AS UNUSED_TABLE_NAME  ),
t_3_Distance AS (SELECT
  Distance_MultBodyAggAux_f2.col0 AS col0,
  Distance_MultBodyAggAux_f2.col1 AS col1,
  MIN(Distance_MultBodyAggAux_f2.logica_value) AS logica_value
FROM
  t_4_Distance_MultBodyAggAux_f2 AS Distance_MultBodyAggAux_f2
GROUP BY Distance_MultBodyAggAux_f2.col0, Distance_MultBodyAggAux_f2.col1 ORDER BY col0, col1),
t_1_ComponentOf AS (SELECT
  t_2_Distance.col0 AS col0,
  MIN(t_2_Distance.col1) AS logica_value
FROM
  t_3_Distance AS t_2_Distance
GROUP BY t_2_Distance.col0 ORDER BY col0)
SELECT
  ComponentOf.col0 AS vertex,
  ComponentOf.logica_value AS component,
  ARRAY_AGG({y: Distance.col1, d: Distance.logica_value} order by - Distance.col1) AS distances
FROM
  t_1_ComponentOf AS ComponentOf, t_3_Distance AS Distance
WHERE
  (Distance.col0 = ComponentOf.col0)
GROUP BY ComponentOf.col0, ComponentOf.logica_value ORDER BY vertex;
