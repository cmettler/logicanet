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
CREATE OR REPLACE TABLE logica_home.D_portal AS SELECT
  0 AS col0,
  0 AS col1,
  0 AS logica_value
FROM
  (SELECT 'singleton' as s) as unused_singleton
WHERE
  (1 = 0);

-- Interacting with table logica_home.D_portal

CREATE OR REPLACE TABLE logica_home.D_portal AS WITH t_1_E AS (SELECT * FROM (
  
    SELECT
      1 AS col0,
      2 AS col1,
      1.0 AS col2
   UNION ALL
  
    SELECT
      2 AS col0,
      3 AS col1,
      2.0 AS col2
   UNION ALL
  
    SELECT
      1 AS col0,
      3 AS col1,
      5.0 AS col2
  
) AS UNUSED_TABLE_NAME  ),
t_3_D_MultBodyAggAux_f1 AS (SELECT * FROM (
  
    SELECT
      t_4_E.col0 AS col0,
      t_4_E.col1 AS col1,
      t_4_E.col2 AS logica_value
    FROM
      t_1_E AS t_4_E
   UNION ALL
  
    SELECT
      D_portal.col0 AS col0,
      t_5_D_portal.col1 AS col1,
      ((D_portal.logica_value) + (t_5_D_portal.logica_value)) AS logica_value
    FROM
      logica_home.D_portal AS D_portal, logica_home.D_portal AS t_5_D_portal
    WHERE
      (t_5_D_portal.col0 = D_portal.col1)
  
) AS UNUSED_TABLE_NAME  )
SELECT
  D_MultBodyAggAux_f1.col0 AS col0,
  D_MultBodyAggAux_f1.col1 AS col1,
  MIN(D_MultBodyAggAux_f1.logica_value) AS logica_value
FROM
  t_3_D_MultBodyAggAux_f1 AS D_MultBodyAggAux_f1
GROUP BY D_MultBodyAggAux_f1.col0, D_MultBodyAggAux_f1.col1;

-- Interacting with table logica_home.D_portal

WITH t_1_E AS (SELECT * FROM (
  
    SELECT
      1 AS col0,
      2 AS col1,
      1.0 AS col2
   UNION ALL
  
    SELECT
      2 AS col0,
      3 AS col1,
      2.0 AS col2
   UNION ALL
  
    SELECT
      1 AS col0,
      3 AS col1,
      5.0 AS col2
  
) AS UNUSED_TABLE_NAME  ),
t_0_D_MultBodyAggAux_f2 AS (SELECT * FROM (
  
    SELECT
      E.col0 AS col0,
      E.col1 AS col1,
      E.col2 AS logica_value
    FROM
      t_1_E AS E
   UNION ALL
  
    SELECT
      D_diamond.col0 AS col0,
      t_2_D_diamond.col1 AS col1,
      ((D_diamond.logica_value) + (t_2_D_diamond.logica_value)) AS logica_value
    FROM
      logica_home.D_portal AS D_diamond, logica_home.D_portal AS t_2_D_diamond
    WHERE
      (t_2_D_diamond.col0 = D_diamond.col1)
  
) AS UNUSED_TABLE_NAME  )
SELECT
  D_MultBodyAggAux_f2.col0 AS col0,
  D_MultBodyAggAux_f2.col1 AS col1,
  MIN(D_MultBodyAggAux_f2.logica_value) AS logica_value
FROM
  t_0_D_MultBodyAggAux_f2 AS D_MultBodyAggAux_f2
GROUP BY D_MultBodyAggAux_f2.col0, D_MultBodyAggAux_f2.col1;
