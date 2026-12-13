SELECT Error("This program requires iteration via Concertina engine.");
-- Initializing DuckDB environment.
create schema if not exists logica_home;
-- Empty record, has to have a field by DuckDB syntax.
drop type if exists logicarecord893574736 cascade; create type logicarecord893574736 as struct(nirvana numeric);
create sequence if not exists eternal_logical_sequence;


-- Logica type: logicarecord481217614
drop type if exists logicarecord481217614 cascade; create type logicarecord481217614 as struct(r logicarecord893574736);

-- Logica type: logicarecord27368009
drop type if exists logicarecord27368009 cascade; create type logicarecord27368009 as struct(x text);

-- Logica type: logicarecord383307722
drop type if exists logicarecord383307722 cascade; create type logicarecord383307722 as struct(a timestamp);

-- Logica type: logicarecord6083990
drop type if exists logicarecord6083990 cascade; create type logicarecord6083990 as struct(x double, y double);

-- Logica type: logicarecord519939597
drop type if exists logicarecord519939597 cascade; create type logicarecord519939597 as struct(args text[], predicate text);

-- Logica type: logicarecord620272473
drop type if exists logicarecord620272473 cascade; create type logicarecord620272473 as struct(arg logicarecord6083990, value logicarecord6083990);

-- Logica type: logicarecord943788025
drop type if exists logicarecord943788025 cascade; create type logicarecord943788025 as struct(model logicarecord519939597[], model_id double);
CREATE OR REPLACE TABLE logica_home.G AS SELECT
  ((CAST(hash(cast(((E'a') || (CAST(x_16.unnested_pod AS TEXT))) as string)) // cast(2 as ubigint) AS INT64)) % (100)) AS col0,
  ((CAST(hash(cast(((E'b') || (CAST(x_16.unnested_pod AS TEXT))) as string)) // cast(2 as ubigint) AS INT64)) % (100)) AS col1
FROM
  (select unnest(Range(1000)) as unnested_pod) as x_16;

-- Interacting with table logica_home.G

CREATE OR REPLACE TABLE logica_home.TC_portal AS SELECT
  0 AS x,
  0 AS y
FROM
  (SELECT 'singleton' as s) as unused_singleton
WHERE
  (1 = 0);

-- Interacting with table logica_home.TC_portal

CREATE OR REPLACE TABLE logica_home.TC_portal AS WITH t_5_TC_MultBodyAggAux_f3 AS (SELECT * FROM (
  
    SELECT
      t_6_G.col0 AS x,
      t_6_G.col1 AS y
    FROM
      logica_home.G AS t_6_G
   UNION ALL
  
    SELECT
      TC_portal.x AS x,
      t_7_G.col1 AS y
    FROM
      logica_home.TC_portal AS TC_portal, logica_home.G AS t_7_G
    WHERE
      (t_7_G.col0 = TC_portal.y)
  
) AS UNUSED_TABLE_NAME  )
SELECT
  TC_MultBodyAggAux_f3.x AS x,
  TC_MultBodyAggAux_f3.y AS y
FROM
  t_5_TC_MultBodyAggAux_f3 AS TC_MultBodyAggAux_f3
GROUP BY TC_MultBodyAggAux_f3.x, TC_MultBodyAggAux_f3.y;

-- Interacting with table logica_home.TC_portal

CREATE OR REPLACE TABLE logica_home.PrevTC_portal AS SELECT
  [{x: 0, y: 0}] AS logica_value
FROM
  (SELECT 'singleton' as s) as unused_singleton
WHERE
  (1 = 0);

-- Interacting with table logica_home.PrevTC_portal

CREATE OR REPLACE TABLE logica_home.Stop_portal AS SELECT
  E'yes' AS atom
FROM
  logica_home.PrevTC_portal AS PrevTC_portal
WHERE
  (PrevTC_portal.logica_value = (SELECT
    ARRAY_AGG((CASE WHEN x_13.unnested_pod = 0 THEN {arg: TC_portal, value: TC_portal} ELSE NULL END).value order by (CASE WHEN x_13.unnested_pod = 0 THEN {arg: TC_portal, value: TC_portal} ELSE NULL END).arg) AS logica_value
  FROM
    logica_home.TC_portal AS TC_portal, (select unnest([0]::double[]) as unnested_pod) as x_13));COPY logica_home.Stop_portal TO '/tmp/logical_stop_1797170617298756_Stop.json';


-- Interacting with table logica_home.Stop_portal

CREATE OR REPLACE TABLE logica_home.PrevTC_portal AS SELECT
  ARRAY_AGG(TC_portal order by TC_portal) AS logica_value
FROM
  logica_home.TC_portal AS TC_portal;

-- Interacting with table logica_home.PrevTC_portal

WITH t_1_TC_MultBodyAggAux_f4 AS (SELECT * FROM (
  
    SELECT
      G.col0 AS x,
      G.col1 AS y
    FROM
      logica_home.G AS G
   UNION ALL
  
    SELECT
      TC_diamond.x AS x,
      t_4_G.col1 AS y
    FROM
      logica_home.TC_portal AS TC_diamond, logica_home.G AS t_4_G
    WHERE
      (t_4_G.col0 = TC_diamond.y)
  
) AS UNUSED_TABLE_NAME  ),
t_0_TC AS (SELECT
  TC_MultBodyAggAux_f4.x AS x,
  TC_MultBodyAggAux_f4.y AS y
FROM
  t_1_TC_MultBodyAggAux_f4 AS TC_MultBodyAggAux_f4
GROUP BY TC_MultBodyAggAux_f4.x, TC_MultBodyAggAux_f4.y)
SELECT
  MAX(1) AS logica_value
FROM
  t_0_TC AS TC;
