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
CREATE OR REPLACE TABLE logica_home.Even_portal AS SELECT
  0 AS col0
FROM
  (SELECT 'singleton' as s) as unused_singleton
WHERE
  (1 = 0);

-- Interacting with table logica_home.Even_portal

CREATE OR REPLACE TABLE logica_home.Odd_portal AS SELECT
  ((Even_portal.col0) + (1)) AS col0
FROM
  logica_home.Even_portal AS Even_portal
WHERE
  (Even_portal.col0 < 6);

-- Interacting with table logica_home.Odd_portal

CREATE OR REPLACE TABLE logica_home.Odd_portal AS SELECT
  0 AS col0
FROM
  (SELECT 'singleton' as s) as unused_singleton
WHERE
  (1 = 0);

-- Interacting with table logica_home.Odd_portal

CREATE OR REPLACE TABLE logica_home.Even_portal AS SELECT * FROM (
  
    SELECT
      ((Odd_portal.col0) + (1)) AS col0
    FROM
      logica_home.Odd_portal AS Odd_portal
    WHERE
      (Odd_portal.col0 < 6)
   UNION ALL
  
    SELECT
      0 AS col0
  
) AS UNUSED_TABLE_NAME  ;

-- Interacting with table logica_home.Even_portal

WITH t_0_Even AS (SELECT * FROM (
  
    SELECT
      ((Odd_diamond.col0) + (1)) AS col0
    FROM
      logica_home.Odd_portal AS Odd_diamond
    WHERE
      (Odd_diamond.col0 < 6)
   UNION ALL
  
    SELECT
      0 AS col0
  
) AS UNUSED_TABLE_NAME  )
SELECT
  ((Even.col0) + (1)) AS col0
FROM
  t_0_Even AS Even
WHERE
  (Even.col0 < 6);
