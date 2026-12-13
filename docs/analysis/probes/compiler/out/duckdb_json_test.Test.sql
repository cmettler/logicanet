-- Initializing DuckDB environment.
create schema if not exists logica_home;
-- Empty record, has to have a field by DuckDB syntax.
drop type if exists logicarecord893574736 cascade; create type logicarecord893574736 as struct(nirvana numeric);
create sequence if not exists eternal_logical_sequence;


-- Logica type: logicarecord481217614
drop type if exists logicarecord481217614 cascade; create type logicarecord481217614 as struct(r logicarecord893574736);

-- Logica type: logicarecord383307722
drop type if exists logicarecord383307722 cascade; create type logicarecord383307722 as struct(a timestamp);

-- Logica type: logicarecord834411998
drop type if exists logicarecord834411998 cascade; create type logicarecord834411998 as struct(d text, e double[]);

-- Logica type: logicarecord519939597
drop type if exists logicarecord519939597 cascade; create type logicarecord519939597 as struct(args text[], predicate text);

-- Logica type: logicarecord726459406
drop type if exists logicarecord726459406 cascade; create type logicarecord726459406 as struct(a double, b double[], c logicarecord834411998);

-- Logica type: logicarecord943788025
drop type if exists logicarecord943788025 cascade; create type logicarecord943788025 as struct(model logicarecord519939597[], model_id double);
WITH t_2_Data AS (SELECT * FROM (
  
    SELECT
      ARRAY_TO_STRING([E'{"a": 1, "b": [1,2]', E' "c": {"d": "A", "e": [1,2,3]}}']::text[], E',') AS logica_value
   UNION ALL
  
    SELECT
      E'{"a": 2, "b": [3,4], "c": {"d": "B", "e": [4,5,6]}}' AS logica_value
  
) AS UNUSED_TABLE_NAME  )
SELECT
  (Data.logica_value::logicarecord726459406).a AS a,
  x_7.unnested_pod AS e_element,
  (Data.logica_value::logicarecord726459406) AS record
FROM
  t_2_Data AS Data, (select unnest((Data.logica_value::logicarecord726459406).c.e) as unnested_pod) as x_7 ORDER BY record, e_element;
