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
CREATE OR REPLACE TABLE logica_home.N_portal AS SELECT
  0 AS col0,
  0 AS logica_value
FROM
  (SELECT 'singleton' as s) as unused_singleton
WHERE
  (1 = 0);

-- Interacting with table logica_home.N_portal

CREATE OR REPLACE TABLE logica_home.N_portal AS SELECT * FROM (
  
    SELECT
      ((N_portal.col0) + (1)) AS col0,
      ((N_portal.logica_value) + (1)) AS logica_value
    FROM
      logica_home.N_portal AS N_portal
    WHERE
      (N_portal.logica_value < 7)
   UNION ALL
  
    SELECT
      ((t_4_N_portal.col0) + (1)) AS col0,
      0 AS logica_value
    FROM
      logica_home.N_portal AS t_4_N_portal
    WHERE
      (t_4_N_portal.logica_value = 0)
   UNION ALL
  
    SELECT
      0 AS col0,
      0 AS logica_value
  
) AS UNUSED_TABLE_NAME  ;

-- Interacting with table logica_home.N_portal

CREATE OR REPLACE TABLE logica_home.PN_portal AS SELECT
  0 AS logica_value
FROM
  (SELECT 'singleton' as s) as unused_singleton
WHERE
  (1 = 0);

-- Interacting with table logica_home.PN_portal

CREATE OR REPLACE TABLE logica_home.Stop_portal AS SELECT
  E'yes' AS atom
FROM
  (SELECT 'singleton' as s) as unused_singleton
WHERE
  ((SELECT
    MAX((CASE WHEN x_2.unnested_pod = 0 THEN N_portal.logica_value ELSE NULL END)) AS logica_value
  FROM
    logica_home.N_portal AS N_portal, (select unnest([0]::double[]) as unnested_pod) as x_2) = (SELECT
    MAX((CASE WHEN x_6.unnested_pod = 0 THEN PN_portal.logica_value ELSE NULL END)) AS logica_value
  FROM
    logica_home.PN_portal AS PN_portal, (select unnest([0]::double[]) as unnested_pod) as x_6));COPY logica_home.Stop_portal TO '/tmp/logical_stop_17971706186179025_Stop.json';


-- Interacting with table logica_home.Stop_portal

CREATE OR REPLACE TABLE logica_home.PN_portal AS SELECT
  N_portal.logica_value AS logica_value
FROM
  logica_home.N_portal AS N_portal;

-- Interacting with table logica_home.PN_portal

SELECT * FROM (
  
    SELECT
      ((N_diamond.col0) + (1)) AS col0,
      ((N_diamond.logica_value) + (1)) AS logica_value
    FROM
      logica_home.N_portal AS N_diamond
    WHERE
      (N_diamond.logica_value < 7)
   UNION ALL
  
    SELECT
      ((N_diamond.col0) + (1)) AS col0,
      0 AS logica_value
    FROM
      logica_home.N_portal AS N_diamond
    WHERE
      (N_diamond.logica_value = 0)
   UNION ALL
  
    SELECT
      0 AS col0,
      0 AS logica_value
  
) AS UNUSED_TABLE_NAME  ORDER BY logica_value, col0 ;
