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
WITH t_1_E AS (SELECT * FROM (
  
    SELECT
      1 AS col0,
      2 AS col1,
      1.0 AS col2
   UNION ALL
  
    SELECT
      2 AS col0,
      3 AS col1,
      2.0 AS col2
   UNION ALL
  
    SELECT
      1 AS col0,
      3 AS col1,
      5.0 AS col2
  
) AS UNUSED_TABLE_NAME  ),
t_8_D_MultBodyAggAux_recursive_head_f1 AS (SELECT * FROM (
  
    SELECT
      t_9_E.col0 AS col0,
      t_9_E.col1 AS col1,
      t_9_E.col2 AS logica_value
    FROM
      t_1_E AS t_9_E
  
) AS UNUSED_TABLE_NAME  ),
t_7_D_r0 AS (SELECT
  D_MultBodyAggAux_recursive_head_f1.col0 AS col0,
  D_MultBodyAggAux_recursive_head_f1.col1 AS col1,
  MIN(D_MultBodyAggAux_recursive_head_f1.logica_value) AS logica_value
FROM
  t_8_D_MultBodyAggAux_recursive_head_f1 AS D_MultBodyAggAux_recursive_head_f1
GROUP BY D_MultBodyAggAux_recursive_head_f1.col0, D_MultBodyAggAux_recursive_head_f1.col1),
t_4_D_MultBodyAggAux_recursive_head_f2 AS (SELECT * FROM (
  
    SELECT
      t_5_E.col0 AS col0,
      t_5_E.col1 AS col1,
      t_5_E.col2 AS logica_value
    FROM
      t_1_E AS t_5_E
   UNION ALL
  
    SELECT
      D_r0.col0 AS col0,
      t_6_D_r0.col1 AS col1,
      ((D_r0.logica_value) + (t_6_D_r0.logica_value)) AS logica_value
    FROM
      t_7_D_r0 AS D_r0, t_7_D_r0 AS t_6_D_r0
    WHERE
      (t_6_D_r0.col0 = D_r0.col1)
  
) AS UNUSED_TABLE_NAME  ),
t_3_D_r1 AS (SELECT
  D_MultBodyAggAux_recursive_head_f2.col0 AS col0,
  D_MultBodyAggAux_recursive_head_f2.col1 AS col1,
  MIN(D_MultBodyAggAux_recursive_head_f2.logica_value) AS logica_value
FROM
  t_4_D_MultBodyAggAux_recursive_head_f2 AS D_MultBodyAggAux_recursive_head_f2
GROUP BY D_MultBodyAggAux_recursive_head_f2.col0, D_MultBodyAggAux_recursive_head_f2.col1),
t_0_D_MultBodyAggAux_recursive_head_f3 AS (SELECT * FROM (
  
    SELECT
      E.col0 AS col0,
      E.col1 AS col1,
      E.col2 AS logica_value
    FROM
      t_1_E AS E
   UNION ALL
  
    SELECT
      D_r1.col0 AS col0,
      t_2_D_r1.col1 AS col1,
      ((D_r1.logica_value) + (t_2_D_r1.logica_value)) AS logica_value
    FROM
      t_3_D_r1 AS D_r1, t_3_D_r1 AS t_2_D_r1
    WHERE
      (t_2_D_r1.col0 = D_r1.col1)
  
) AS UNUSED_TABLE_NAME  )
SELECT
  D_MultBodyAggAux_recursive_head_f3.col0 AS col0,
  D_MultBodyAggAux_recursive_head_f3.col1 AS col1,
  MIN(D_MultBodyAggAux_recursive_head_f3.logica_value) AS logica_value
FROM
  t_0_D_MultBodyAggAux_recursive_head_f3 AS D_MultBodyAggAux_recursive_head_f3
GROUP BY D_MultBodyAggAux_recursive_head_f3.col0, D_MultBodyAggAux_recursive_head_f3.col1;
