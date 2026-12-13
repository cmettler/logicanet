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

-- Logica type: logicarecord884343024
drop type if exists logicarecord884343024 cascade; create type logicarecord884343024 as struct(arg double, value double);

-- Logica type: logicarecord519939597
drop type if exists logicarecord519939597 cascade; create type logicarecord519939597 as struct(args text[], predicate text);

-- Logica type: logicarecord943788025
drop type if exists logicarecord943788025 cascade; create type logicarecord943788025 as struct(model logicarecord519939597[], model_id double);
CREATE OR REPLACE TABLE logica_home.N_ifr0 AS SELECT * FROM (
  
    SELECT
      0 AS logica_value
    FROM
      (SELECT 'singleton' as s) as unused_singleton
    WHERE
      ((/* nil */ SELECT NULL FROM (SELECT 42 AS MONAD) AS NIRVANA WHERE MONAD = 0) IS NULL)
  
) AS UNUSED_TABLE_NAME  ;

-- Interacting with table logica_home.N_ifr0

CREATE OR REPLACE TABLE logica_home.N_ifr1 AS SELECT * FROM (
  
    SELECT
      ((N_ifr0.logica_value) + (1)) AS logica_value
    FROM
      logica_home.N_ifr0 AS N_ifr0
   UNION ALL
  
    SELECT
      0 AS logica_value
    FROM
      (SELECT 'singleton' as s) as unused_singleton
    WHERE
      ((SELECT
        MIN((CASE WHEN x_18.unnested_pod = 0 THEN 1 ELSE NULL END)) AS logica_value
      FROM
        logica_home.N_ifr0 AS t_1_N_ifr0, (select unnest([0]::double[]) as unnested_pod) as x_18) IS NULL)
  
) AS UNUSED_TABLE_NAME  ;

-- Interacting with table logica_home.N_ifr1

CREATE OR REPLACE TABLE logica_home.N_ifr2 AS SELECT * FROM (
  
    SELECT
      ((N_ifr1.logica_value) + (1)) AS logica_value
    FROM
      logica_home.N_ifr1 AS N_ifr1
   UNION ALL
  
    SELECT
      0 AS logica_value
    FROM
      (SELECT 'singleton' as s) as unused_singleton
    WHERE
      ((SELECT
        MIN((CASE WHEN x_20.unnested_pod = 0 THEN 1 ELSE NULL END)) AS logica_value
      FROM
        logica_home.N_ifr1 AS t_2_N_ifr1, (select unnest([0]::double[]) as unnested_pod) as x_20) IS NULL)
  
) AS UNUSED_TABLE_NAME  ;

-- Interacting with table logica_home.N_ifr2

CREATE OR REPLACE TABLE logica_home.N_ifr1 AS SELECT * FROM (
  
    SELECT
      ((N_ifr2.logica_value) + (1)) AS logica_value
    FROM
      logica_home.N_ifr2 AS N_ifr2
   UNION ALL
  
    SELECT
      0 AS logica_value
    FROM
      (SELECT 'singleton' as s) as unused_singleton
    WHERE
      ((SELECT
        MIN((CASE WHEN x_22.unnested_pod = 0 THEN 1 ELSE NULL END)) AS logica_value
      FROM
        logica_home.N_ifr2 AS t_3_N_ifr2, (select unnest([0]::double[]) as unnested_pod) as x_22) IS NULL)
  
) AS UNUSED_TABLE_NAME  ;

-- Interacting with table logica_home.N_ifr1

CREATE OR REPLACE TABLE logica_home.N AS SELECT * FROM (
  
    SELECT
      ((N_ifr3.logica_value) + (1)) AS logica_value
    FROM
      logica_home.N_ifr1 AS N_ifr3
   UNION ALL
  
    SELECT
      0 AS logica_value
    FROM
      (SELECT 'singleton' as s) as unused_singleton
    WHERE
      ((SELECT
        MIN((CASE WHEN x_24.unnested_pod = 0 THEN 1 ELSE NULL END)) AS logica_value
      FROM
        logica_home.N_ifr1 AS t_4_N_ifr3, (select unnest([0]::double[]) as unnested_pod) as x_24) IS NULL)
  
) AS UNUSED_TABLE_NAME  ;

-- Interacting with table logica_home.N

CREATE OR REPLACE TABLE logica_home.S_ifr1 AS SELECT
  E'yes' AS col0
FROM
  logica_home.N_ifr2 AS N_ifr2
WHERE
  (N_ifr2.logica_value > 10);COPY logica_home.S_ifr1 TO '/tmp/logical_stop_17971706158930254_S.json';


-- Interacting with table logica_home.S_ifr1

CREATE OR REPLACE TABLE logica_home.S_ifr2 AS SELECT
  E'yes' AS col0
FROM
  logica_home.N_ifr1 AS N_ifr1
WHERE
  (N_ifr1.logica_value > 10);COPY logica_home.S_ifr2 TO '/tmp/logical_stop_17971706158930254_S.json';


-- Interacting with table logica_home.S_ifr2

SELECT
  NOT ((SELECT
  MIN((CASE WHEN x_3.unnested_pod = 0 THEN 1 ELSE NULL END)) AS logica_value
FROM
  logica_home.N AS N, (select unnest([0]::double[]) as unnested_pod) as x_3
WHERE
  (N.logica_value > 10)) IS NULL) AS col0,
  NOT ((SELECT
  MIN((CASE WHEN x_27.unnested_pod = 0 THEN 1 ELSE NULL END)) AS logica_value
FROM
  logica_home.N AS t_5_N, (select unnest([0]::double[]) as unnested_pod) as x_27
WHERE
  (t_5_N.logica_value < 20)) IS NULL) AS col1,
  (SELECT
  ARRAY_AGG((CASE WHEN x_36.unnested_pod = 0 THEN {arg: t_7_N.logica_value, value: t_7_N.logica_value} ELSE NULL END).value order by (CASE WHEN x_36.unnested_pod = 0 THEN {arg: t_7_N.logica_value, value: t_7_N.logica_value} ELSE NULL END).arg) AS logica_value
FROM
  logica_home.N AS t_7_N, (select unnest([0]::double[]) as unnested_pod) as x_36) AS col2;
