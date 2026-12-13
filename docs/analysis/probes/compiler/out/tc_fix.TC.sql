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

-- Logica type: logicarecord599365031
drop type if exists logicarecord599365031 cascade; create type logicarecord599365031 as struct(col0 double, col1 double);

-- Logica type: logicarecord519939597
drop type if exists logicarecord519939597 cascade; create type logicarecord519939597 as struct(args text[], predicate text);

-- Logica type: logicarecord325251662
drop type if exists logicarecord325251662 cascade; create type logicarecord325251662 as struct(arg logicarecord599365031, value logicarecord599365031);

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

CREATE OR REPLACE TABLE logica_home.TC_before AS SELECT
  TC_portal.*
FROM
  logica_home.TC_portal AS TC_portal;

-- Interacting with table logica_home.TC_before

CREATE OR REPLACE TABLE logica_home.TC_fixpoint AS SELECT
  E'yes' AS atom
FROM
  (SELECT 'singleton' as s) as unused_singleton
WHERE
  ((SELECT
    ARRAY_AGG((CASE WHEN x_7.unnested_pod = 0 THEN {arg: TC_before, value: TC_before} ELSE NULL END).value order by (CASE WHEN x_7.unnested_pod = 0 THEN {arg: TC_before, value: TC_before} ELSE NULL END).arg) AS logica_value
  FROM
    logica_home.TC_before AS TC_before, (select unnest([0]::double[]) as unnested_pod) as x_7) = (SELECT
    ARRAY_AGG((CASE WHEN x_21.unnested_pod = 0 THEN {arg: TC_diamond, value: TC_diamond} ELSE NULL END).value order by (CASE WHEN x_21.unnested_pod = 0 THEN {arg: TC_diamond, value: TC_diamond} ELSE NULL END).arg) AS logica_value
  FROM
    logica_home.TC_portal AS TC_diamond, (select unnest([0]::double[]) as unnested_pod) as x_21));COPY logica_home.TC_fixpoint TO '/tmp/logical_stop_17971705442706008_TC_fixpoint.json';


-- Interacting with table logica_home.TC_fixpoint

WITH t_1_Edge AS (SELECT * FROM (
  
    SELECT
      1 AS col0,
      2 AS col1
   UNION ALL
  
    SELECT
      2 AS col0,
      3 AS col1
  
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
