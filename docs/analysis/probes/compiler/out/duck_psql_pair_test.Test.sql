-- Initializing DuckDB environment.
create schema if not exists logica_home;
-- Empty record, has to have a field by DuckDB syntax.
drop type if exists logicarecord893574736 cascade; create type logicarecord893574736 as struct(nirvana numeric);
create sequence if not exists eternal_logical_sequence;


-- Logica type: logicarecord481217614
drop type if exists logicarecord481217614 cascade; create type logicarecord481217614 as struct(r logicarecord893574736);

-- Logica type: logicarecord383307722
drop type if exists logicarecord383307722 cascade; create type logicarecord383307722 as struct(a timestamp);

-- Logica type: logicarecord929842458
drop type if exists logicarecord929842458 cascade; create type logicarecord929842458 as struct(length double, word text);

-- Logica type: logicarecord519939597
drop type if exists logicarecord519939597 cascade; create type logicarecord519939597 as struct(args text[], predicate text);

-- Logica type: logicarecord615622689
drop type if exists logicarecord615622689 cascade; create type logicarecord615622689 as struct(arg double, value logicarecord929842458);

-- Logica type: logicarecord943788025
drop type if exists logicarecord943788025 cascade; create type logicarecord943788025 as struct(model logicarecord519939597[], model_id double);
WITH t_1_Word AS (SELECT * FROM (
  
    SELECT
      E'fire' AS col0
   UNION ALL
  
    SELECT
      E'water' AS col0
   UNION ALL
  
    SELECT
      E'wind' AS col0
   UNION ALL
  
    SELECT
      E'sun' AS col0
  
) AS UNUSED_TABLE_NAME  )
SELECT
  ARRAY_AGG({word: Word.col0, length: LENGTH(Word.col0)} order by LENGTH(Word.col0)) AS logica_value
FROM
  t_1_Word AS Word;
