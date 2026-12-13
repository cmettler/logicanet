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

-- Logica type: logicarecord519939597
drop type if exists logicarecord519939597 cascade; create type logicarecord519939597 as struct(args text[], predicate text);

-- Logica type: logicarecord943788025
drop type if exists logicarecord943788025 cascade; create type logicarecord943788025 as struct(model logicarecord519939597[], model_id double);
CREATE OR REPLACE TABLE logica_home.TC_portal AS SELECT
  0 AS col0,
  0 AS col1
FROM
  (SELECT 'singleton' as s) as unused_singleton
WHERE
  (1 = 0);

-- Interacting with table logica_home.TC_portal

CREATE OR REPLACE TABLE logica_home.TC_portal AS WITH t_1_Edge AS (SELECT * FROM (
  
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
  
) AS UNUSED_TABLE_NAME  ),
t_3_TC_MultBodyAggAux_f1 AS (SELECT * FROM (
  
    SELECT
      t_4_Edge.col0 AS col0,
      t_4_Edge.col1 AS col1
    FROM
      t_1_Edge AS t_4_Edge
   UNION ALL
  
    SELECT
      TC_portal.col0 AS col0,
      t_5_Edge.col1 AS col1
    FROM
      logica_home.TC_portal AS TC_portal, t_1_Edge AS t_5_Edge
    WHERE
      (t_5_Edge.col0 = TC_portal.col1)
  
) AS UNUSED_TABLE_NAME  )
SELECT
  TC_MultBodyAggAux_f1.col0 AS col0,
  TC_MultBodyAggAux_f1.col1 AS col1
FROM
  t_3_TC_MultBodyAggAux_f1 AS TC_MultBodyAggAux_f1
GROUP BY TC_MultBodyAggAux_f1.col0, TC_MultBodyAggAux_f1.col1;

-- Interacting with table logica_home.TC_portal

WITH t_1_Edge AS (SELECT * FROM (
  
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
  
) AS UNUSED_TABLE_NAME  ),
t_0_TC_MultBodyAggAux_f2 AS (SELECT * FROM (
  
    SELECT
      Edge.col0 AS col0,
      Edge.col1 AS col1
    FROM
      t_1_Edge AS Edge
   UNION ALL
  
    SELECT
      TC_diamond.col0 AS col0,
      t_2_Edge.col1 AS col1
    FROM
      logica_home.TC_portal AS TC_diamond, t_1_Edge AS t_2_Edge
    WHERE
      (t_2_Edge.col0 = TC_diamond.col1)
  
) AS UNUSED_TABLE_NAME  )
SELECT
  TC_MultBodyAggAux_f2.col0 AS col0,
  TC_MultBodyAggAux_f2.col1 AS col1
FROM
  t_0_TC_MultBodyAggAux_f2 AS TC_MultBodyAggAux_f2
GROUP BY TC_MultBodyAggAux_f2.col0, TC_MultBodyAggAux_f2.col1;
