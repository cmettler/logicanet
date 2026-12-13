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
WITH t_1_Edge AS (SELECT * FROM (
  
    SELECT
      1 AS col0,
      2 AS col1
   UNION ALL
  
    SELECT
      2 AS col0,
      3 AS col1
   UNION ALL
  
    SELECT
      3 AS col0,
      4 AS col1
  
) AS UNUSED_TABLE_NAME  ),
t_12_TC_MultBodyAggAux_recursive_head_f1 AS (SELECT * FROM (
  
    SELECT
      t_13_Edge.col0 AS col0,
      t_13_Edge.col1 AS col1
    FROM
      t_1_Edge AS t_13_Edge
  
) AS UNUSED_TABLE_NAME  ),
t_11_TC_r0 AS (SELECT
  TC_MultBodyAggAux_recursive_head_f1.col0 AS col0,
  TC_MultBodyAggAux_recursive_head_f1.col1 AS col1
FROM
  t_12_TC_MultBodyAggAux_recursive_head_f1 AS TC_MultBodyAggAux_recursive_head_f1
GROUP BY TC_MultBodyAggAux_recursive_head_f1.col0, TC_MultBodyAggAux_recursive_head_f1.col1),
t_8_TC_MultBodyAggAux_recursive_head_f2 AS (SELECT * FROM (
  
    SELECT
      t_9_Edge.col0 AS col0,
      t_9_Edge.col1 AS col1
    FROM
      t_1_Edge AS t_9_Edge
   UNION ALL
  
    SELECT
      TC_r0.col0 AS col0,
      t_10_Edge.col1 AS col1
    FROM
      t_11_TC_r0 AS TC_r0, t_1_Edge AS t_10_Edge
    WHERE
      (t_10_Edge.col0 = TC_r0.col1)
  
) AS UNUSED_TABLE_NAME  ),
t_7_TC_r1 AS (SELECT
  TC_MultBodyAggAux_recursive_head_f2.col0 AS col0,
  TC_MultBodyAggAux_recursive_head_f2.col1 AS col1
FROM
  t_8_TC_MultBodyAggAux_recursive_head_f2 AS TC_MultBodyAggAux_recursive_head_f2
GROUP BY TC_MultBodyAggAux_recursive_head_f2.col0, TC_MultBodyAggAux_recursive_head_f2.col1),
t_4_TC_MultBodyAggAux_recursive_head_f3 AS (SELECT * FROM (
  
    SELECT
      t_5_Edge.col0 AS col0,
      t_5_Edge.col1 AS col1
    FROM
      t_1_Edge AS t_5_Edge
   UNION ALL
  
    SELECT
      TC_r1.col0 AS col0,
      t_6_Edge.col1 AS col1
    FROM
      t_7_TC_r1 AS TC_r1, t_1_Edge AS t_6_Edge
    WHERE
      (t_6_Edge.col0 = TC_r1.col1)
  
) AS UNUSED_TABLE_NAME  ),
t_3_TC_r2 AS (SELECT
  TC_MultBodyAggAux_recursive_head_f3.col0 AS col0,
  TC_MultBodyAggAux_recursive_head_f3.col1 AS col1
FROM
  t_4_TC_MultBodyAggAux_recursive_head_f3 AS TC_MultBodyAggAux_recursive_head_f3
GROUP BY TC_MultBodyAggAux_recursive_head_f3.col0, TC_MultBodyAggAux_recursive_head_f3.col1),
t_0_TC_MultBodyAggAux_recursive_head_f4 AS (SELECT * FROM (
  
    SELECT
      Edge.col0 AS col0,
      Edge.col1 AS col1
    FROM
      t_1_Edge AS Edge
   UNION ALL
  
    SELECT
      TC_r2.col0 AS col0,
      t_2_Edge.col1 AS col1
    FROM
      t_3_TC_r2 AS TC_r2, t_1_Edge AS t_2_Edge
    WHERE
      (t_2_Edge.col0 = TC_r2.col1)
  
) AS UNUSED_TABLE_NAME  )
SELECT
  TC_MultBodyAggAux_recursive_head_f4.col0 AS col0,
  TC_MultBodyAggAux_recursive_head_f4.col1 AS col1
FROM
  t_0_TC_MultBodyAggAux_recursive_head_f4 AS TC_MultBodyAggAux_recursive_head_f4
GROUP BY TC_MultBodyAggAux_recursive_head_f4.col0, TC_MultBodyAggAux_recursive_head_f4.col1;
