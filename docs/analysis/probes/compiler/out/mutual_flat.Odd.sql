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
WITH t_3_Even_r0 AS (SELECT * FROM (
  
    SELECT
      0 AS col0
  
) AS UNUSED_TABLE_NAME  ),
t_2_Even_r1 AS (SELECT * FROM (
  
    SELECT
      ((((Even_r0.col0) + (1))) + (1)) AS col0
    FROM
      t_3_Even_r0 AS Even_r0
    WHERE
      (((Even_r0.col0) + (1)) < 6) AND
      (Even_r0.col0 < 6)
   UNION ALL
  
    SELECT
      0 AS col0
  
) AS UNUSED_TABLE_NAME  ),
t_1_Even_r2 AS (SELECT * FROM (
  
    SELECT
      ((((Even_r1.col0) + (1))) + (1)) AS col0
    FROM
      t_2_Even_r1 AS Even_r1
    WHERE
      (((Even_r1.col0) + (1)) < 6) AND
      (Even_r1.col0 < 6)
   UNION ALL
  
    SELECT
      0 AS col0
  
) AS UNUSED_TABLE_NAME  ),
t_0_Even AS (SELECT * FROM (
  
    SELECT
      ((((Even_r2.col0) + (1))) + (1)) AS col0
    FROM
      t_1_Even_r2 AS Even_r2
    WHERE
      (((Even_r2.col0) + (1)) < 6) AND
      (Even_r2.col0 < 6)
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
