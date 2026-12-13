-- Initializing DuckDB environment.
create schema if not exists logica_home;
-- Empty record, has to have a field by DuckDB syntax.
drop type if exists logicarecord893574736 cascade; create type logicarecord893574736 as struct(nirvana numeric);
create sequence if not exists eternal_logical_sequence;


-- Logica type: logicarecord481217614
drop type if exists logicarecord481217614 cascade; create type logicarecord481217614 as struct(r logicarecord893574736);

-- Logica type: logicarecord383307722
drop type if exists logicarecord383307722 cascade; create type logicarecord383307722 as struct(a timestamp);

-- Logica type: logicarecord183863755
drop type if exists logicarecord183863755 cascade; create type logicarecord183863755 as struct(arg text, value double);

-- Logica type: logicarecord519939597
drop type if exists logicarecord519939597 cascade; create type logicarecord519939597 as struct(args text[], predicate text);

-- Logica type: logicarecord809121950
drop type if exists logicarecord809121950 cascade; create type logicarecord809121950 as struct("Q" logicarecord183863755[]);

-- Logica type: logicarecord500685470
drop type if exists logicarecord500685470 cascade; create type logicarecord500685470 as struct("P" logicarecord183863755[]);

-- Logica type: logicarecord705132259
drop type if exists logicarecord705132259 cascade; create type logicarecord705132259 as struct(arg text, value logicarecord183863755);

-- Logica type: logicarecord943788025
drop type if exists logicarecord943788025 cascade; create type logicarecord943788025 as struct(model logicarecord519939597[], model_id double);
WITH t_4_Q_MultBodyAggAux AS (SELECT * FROM (
  
    SELECT
      E'a' AS col0,
      []::text[] AS logica_value
   UNION ALL
  
    SELECT
      E'a' AS col0,
      [E'A', E'B']::text[] AS logica_value
   UNION ALL
  
    SELECT
      E'a' AS col0,
      [E'C', E'D']::text[] AS logica_value
   UNION ALL
  
    SELECT
      E'b' AS col0,
      [E'123']::text[] AS logica_value
   UNION ALL
  
    SELECT
      E'b' AS col0,
      [E'456']::text[] AS logica_value
  
) AS UNUSED_TABLE_NAME  ),
t_3_Q AS (SELECT
  Q_MultBodyAggAux.col0 AS col0,
  LIST_REDUCE(LIST(Q_MultBodyAggAux.logica_value), (a, b) -> a || b) AS logica_value
FROM
  t_4_Q_MultBodyAggAux AS Q_MultBodyAggAux
GROUP BY Q_MultBodyAggAux.col0),
t_16_P_MultBodyAggAux AS (SELECT * FROM (
  
    SELECT
      E'a' AS col0,
      E'' AS logica_value
   UNION ALL
  
    SELECT
      E'a' AS col0,
      E'AB' AS logica_value
   UNION ALL
  
    SELECT
      E'a' AS col0,
      E'CD' AS logica_value
   UNION ALL
  
    SELECT
      E'b' AS col0,
      E'123' AS logica_value
   UNION ALL
  
    SELECT
      E'b' AS col0,
      E'456' AS logica_value
  
) AS UNUSED_TABLE_NAME  ),
t_15_P AS (SELECT
  P_MultBodyAggAux.col0 AS col0,
  LIST_REDUCE(LIST(P_MultBodyAggAux.logica_value), (a, b) -> a || b) AS logica_value
FROM
  t_16_P_MultBodyAggAux AS P_MultBodyAggAux
GROUP BY P_MultBodyAggAux.col0)
SELECT
  {"Q": (SELECT
  ARRAY_AGG((CASE WHEN x_42.unnested_pod = 0 THEN {arg: t_6_Q.col0, value: {arg: t_6_Q.col0, value: LEN(t_6_Q.logica_value)}} ELSE NULL END).value order by (CASE WHEN x_42.unnested_pod = 0 THEN {arg: t_6_Q.col0, value: {arg: t_6_Q.col0, value: LEN(t_6_Q.logica_value)}} ELSE NULL END).arg) AS logica_value
FROM
  t_3_Q AS t_6_Q, (select unnest([0]::double[]) as unnested_pod) as x_42)} AS col0,
  {"P": (SELECT
  ARRAY_AGG((CASE WHEN x_102.unnested_pod = 0 THEN {arg: t_18_P.col0, value: {arg: t_18_P.col0, value: LEN(t_18_P.logica_value)}} ELSE NULL END).value order by (CASE WHEN x_102.unnested_pod = 0 THEN {arg: t_18_P.col0, value: {arg: t_18_P.col0, value: LEN(t_18_P.logica_value)}} ELSE NULL END).arg) AS logica_value
FROM
  t_15_P AS t_18_P, (select unnest([0]::double[]) as unnested_pod) as x_102)} AS col1;
