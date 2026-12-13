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
CREATE OR REPLACE TABLE logica_home.Even_ifr0 AS SELECT * FROM (
  
    SELECT
      0 AS col0
  
) AS UNUSED_TABLE_NAME  ;

-- Interacting with table logica_home.Even_ifr0

CREATE OR REPLACE TABLE logica_home.Odd_ifr1 AS SELECT
  ((Even_ifr0.col0) + (1)) AS col0
FROM
  logica_home.Even_ifr0 AS Even_ifr0
WHERE
  (Even_ifr0.col0 < 6);

-- Interacting with table logica_home.Odd_ifr1

CREATE OR REPLACE TABLE logica_home.Even_ifr2 AS SELECT * FROM (
  
    SELECT
      ((Odd_ifr1.col0) + (1)) AS col0
    FROM
      logica_home.Odd_ifr1 AS Odd_ifr1
    WHERE
      (Odd_ifr1.col0 < 6)
   UNION ALL
  
    SELECT
      0 AS col0
  
) AS UNUSED_TABLE_NAME  ;

-- Interacting with table logica_home.Even_ifr2

CREATE OR REPLACE TABLE logica_home.Odd_ifr1 AS SELECT
  ((Even_ifr2.col0) + (1)) AS col0
FROM
  logica_home.Even_ifr2 AS Even_ifr2
WHERE
  (Even_ifr2.col0 < 6);

-- Interacting with table logica_home.Odd_ifr1

CREATE OR REPLACE TABLE logica_home.Even_ifr1 AS SELECT * FROM (
  
    SELECT
      0 AS col0
  
) AS UNUSED_TABLE_NAME  ;

-- Interacting with table logica_home.Even_ifr1

CREATE OR REPLACE TABLE logica_home.Odd_ifr2 AS SELECT
  ((Even_ifr1.col0) + (1)) AS col0
FROM
  logica_home.Even_ifr1 AS Even_ifr1
WHERE
  (Even_ifr1.col0 < 6);

-- Interacting with table logica_home.Odd_ifr2

CREATE OR REPLACE TABLE logica_home.Even_ifr1 AS SELECT * FROM (
  
    SELECT
      ((Odd_ifr2.col0) + (1)) AS col0
    FROM
      logica_home.Odd_ifr2 AS Odd_ifr2
    WHERE
      (Odd_ifr2.col0 < 6)
   UNION ALL
  
    SELECT
      0 AS col0
  
) AS UNUSED_TABLE_NAME  ;

-- Interacting with table logica_home.Even_ifr1

SELECT * FROM (
  
    SELECT
      ((Odd_ifr3.col0) + (1)) AS col0
    FROM
      logica_home.Odd_ifr1 AS Odd_ifr3
    WHERE
      (Odd_ifr3.col0 < 6)
   UNION ALL
  
    SELECT
      0 AS col0
  
) AS UNUSED_TABLE_NAME  ;
