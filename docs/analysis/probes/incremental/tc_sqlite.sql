-- ==== TC
WITH t_0_Edge AS (SELECT * FROM (
  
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
t_21_TC_r0 AS (SELECT * FROM (
  
    SELECT
      t_22_Edge.col0 AS col0,
      t_22_Edge.col1 AS col1
    FROM
      t_0_Edge AS t_22_Edge
  
) AS UNUSED_TABLE_NAME  ),
t_18_TC_r1 AS (SELECT * FROM (
  
    SELECT
      t_19_Edge.col0 AS col0,
      t_19_Edge.col1 AS col1
    FROM
      t_0_Edge AS t_19_Edge
   UNION ALL
  
    SELECT
      TC_r0.col0 AS col0,
      t_20_Edge.col1 AS col1
    FROM
      t_21_TC_r0 AS TC_r0, t_0_Edge AS t_20_Edge
    WHERE
      (t_20_Edge.col0 = TC_r0.col1)
  
) AS UNUSED_TABLE_NAME  ),
t_15_TC_r2 AS (SELECT * FROM (
  
    SELECT
      t_16_Edge.col0 AS col0,
      t_16_Edge.col1 AS col1
    FROM
      t_0_Edge AS t_16_Edge
   UNION ALL
  
    SELECT
      TC_r1.col0 AS col0,
      t_17_Edge.col1 AS col1
    FROM
      t_18_TC_r1 AS TC_r1, t_0_Edge AS t_17_Edge
    WHERE
      (t_17_Edge.col0 = TC_r1.col1)
  
) AS UNUSED_TABLE_NAME  ),
t_12_TC_r3 AS (SELECT * FROM (
  
    SELECT
      t_13_Edge.col0 AS col0,
      t_13_Edge.col1 AS col1
    FROM
      t_0_Edge AS t_13_Edge
   UNION ALL
  
    SELECT
      TC_r2.col0 AS col0,
      t_14_Edge.col1 AS col1
    FROM
      t_15_TC_r2 AS TC_r2, t_0_Edge AS t_14_Edge
    WHERE
      (t_14_Edge.col0 = TC_r2.col1)
  
) AS UNUSED_TABLE_NAME  ),
t_9_TC_r4 AS (SELECT * FROM (
  
    SELECT
      t_10_Edge.col0 AS col0,
      t_10_Edge.col1 AS col1
    FROM
      t_0_Edge AS t_10_Edge
   UNION ALL
  
    SELECT
      TC_r3.col0 AS col0,
      t_11_Edge.col1 AS col1
    FROM
      t_12_TC_r3 AS TC_r3, t_0_Edge AS t_11_Edge
    WHERE
      (t_11_Edge.col0 = TC_r3.col1)
  
) AS UNUSED_TABLE_NAME  ),
t_6_TC_r5 AS (SELECT * FROM (
  
    SELECT
      t_7_Edge.col0 AS col0,
      t_7_Edge.col1 AS col1
    FROM
      t_0_Edge AS t_7_Edge
   UNION ALL
  
    SELECT
      TC_r4.col0 AS col0,
      t_8_Edge.col1 AS col1
    FROM
      t_9_TC_r4 AS TC_r4, t_0_Edge AS t_8_Edge
    WHERE
      (t_8_Edge.col0 = TC_r4.col1)
  
) AS UNUSED_TABLE_NAME  ),
t_3_TC_r6 AS (SELECT * FROM (
  
    SELECT
      t_4_Edge.col0 AS col0,
      t_4_Edge.col1 AS col1
    FROM
      t_0_Edge AS t_4_Edge
   UNION ALL
  
    SELECT
      TC_r5.col0 AS col0,
      t_5_Edge.col1 AS col1
    FROM
      t_6_TC_r5 AS TC_r5, t_0_Edge AS t_5_Edge
    WHERE
      (t_5_Edge.col0 = TC_r5.col1)
  
) AS UNUSED_TABLE_NAME  ),
t_0_TC_r7 AS (SELECT * FROM (
  
    SELECT
      t_1_Edge.col0 AS col0,
      t_1_Edge.col1 AS col1
    FROM
      t_0_Edge AS t_1_Edge
   UNION ALL
  
    SELECT
      TC_r6.col0 AS col0,
      t_2_Edge.col1 AS col1
    FROM
      t_3_TC_r6 AS TC_r6, t_0_Edge AS t_2_Edge
    WHERE
      (t_2_Edge.col0 = TC_r6.col1)
  
) AS UNUSED_TABLE_NAME  )
SELECT * FROM (
  
    SELECT
      Edge.col0 AS col0,
      Edge.col1 AS col1
    FROM
      t_0_Edge AS Edge
   UNION ALL
  
    SELECT
      TC_r7.col0 AS col0,
      Edge.col1 AS col1
    FROM
      t_0_TC_r7 AS TC_r7, t_0_Edge AS Edge
    WHERE
      (Edge.col0 = TC_r7.col1)
  
) AS UNUSED_TABLE_NAME  ;
-- ==== Dist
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
t_24_Dist_MultBodyAggAux_recursive_head_f1 AS (SELECT * FROM (
  
    SELECT
      1 AS col0,
      0 AS logica_value
  
) AS UNUSED_TABLE_NAME  ),
t_23_Dist_r0 AS (SELECT
  Dist_MultBodyAggAux_recursive_head_f1.col0 AS col0,
  MIN(Dist_MultBodyAggAux_recursive_head_f1.logica_value) AS logica_value
FROM
  t_24_Dist_MultBodyAggAux_recursive_head_f1 AS Dist_MultBodyAggAux_recursive_head_f1
GROUP BY Dist_MultBodyAggAux_recursive_head_f1.col0),
t_21_Dist_MultBodyAggAux_recursive_head_f2 AS (SELECT * FROM (
  
    SELECT
      t_22_Edge.col1 AS col0,
      ((Dist_r0.logica_value) + (1)) AS logica_value
    FROM
      t_1_Edge AS t_22_Edge, t_23_Dist_r0 AS Dist_r0
    WHERE
      (Dist_r0.col0 = t_22_Edge.col0)
   UNION ALL
  
    SELECT
      1 AS col0,
      0 AS logica_value
  
) AS UNUSED_TABLE_NAME  ),
t_20_Dist_r1 AS (SELECT
  Dist_MultBodyAggAux_recursive_head_f2.col0 AS col0,
  MIN(Dist_MultBodyAggAux_recursive_head_f2.logica_value) AS logica_value
FROM
  t_21_Dist_MultBodyAggAux_recursive_head_f2 AS Dist_MultBodyAggAux_recursive_head_f2
GROUP BY Dist_MultBodyAggAux_recursive_head_f2.col0),
t_18_Dist_MultBodyAggAux_recursive_head_f3 AS (SELECT * FROM (
  
    SELECT
      t_19_Edge.col1 AS col0,
      ((Dist_r1.logica_value) + (1)) AS logica_value
    FROM
      t_1_Edge AS t_19_Edge, t_20_Dist_r1 AS Dist_r1
    WHERE
      (Dist_r1.col0 = t_19_Edge.col0)
   UNION ALL
  
    SELECT
      1 AS col0,
      0 AS logica_value
  
) AS UNUSED_TABLE_NAME  ),
t_17_Dist_r2 AS (SELECT
  Dist_MultBodyAggAux_recursive_head_f3.col0 AS col0,
  MIN(Dist_MultBodyAggAux_recursive_head_f3.logica_value) AS logica_value
FROM
  t_18_Dist_MultBodyAggAux_recursive_head_f3 AS Dist_MultBodyAggAux_recursive_head_f3
GROUP BY Dist_MultBodyAggAux_recursive_head_f3.col0),
t_15_Dist_MultBodyAggAux_recursive_head_f4 AS (SELECT * FROM (
  
    SELECT
      t_16_Edge.col1 AS col0,
      ((Dist_r2.logica_value) + (1)) AS logica_value
    FROM
      t_1_Edge AS t_16_Edge, t_17_Dist_r2 AS Dist_r2
    WHERE
      (Dist_r2.col0 = t_16_Edge.col0)
   UNION ALL
  
    SELECT
      1 AS col0,
      0 AS logica_value
  
) AS UNUSED_TABLE_NAME  ),
t_14_Dist_r3 AS (SELECT
  Dist_MultBodyAggAux_recursive_head_f4.col0 AS col0,
  MIN(Dist_MultBodyAggAux_recursive_head_f4.logica_value) AS logica_value
FROM
  t_15_Dist_MultBodyAggAux_recursive_head_f4 AS Dist_MultBodyAggAux_recursive_head_f4
GROUP BY Dist_MultBodyAggAux_recursive_head_f4.col0),
t_12_Dist_MultBodyAggAux_recursive_head_f5 AS (SELECT * FROM (
  
    SELECT
      t_13_Edge.col1 AS col0,
      ((Dist_r3.logica_value) + (1)) AS logica_value
    FROM
      t_1_Edge AS t_13_Edge, t_14_Dist_r3 AS Dist_r3
    WHERE
      (Dist_r3.col0 = t_13_Edge.col0)
   UNION ALL
  
    SELECT
      1 AS col0,
      0 AS logica_value
  
) AS UNUSED_TABLE_NAME  ),
t_11_Dist_r4 AS (SELECT
  Dist_MultBodyAggAux_recursive_head_f5.col0 AS col0,
  MIN(Dist_MultBodyAggAux_recursive_head_f5.logica_value) AS logica_value
FROM
  t_12_Dist_MultBodyAggAux_recursive_head_f5 AS Dist_MultBodyAggAux_recursive_head_f5
GROUP BY Dist_MultBodyAggAux_recursive_head_f5.col0),
t_9_Dist_MultBodyAggAux_recursive_head_f6 AS (SELECT * FROM (
  
    SELECT
      t_10_Edge.col1 AS col0,
      ((Dist_r4.logica_value) + (1)) AS logica_value
    FROM
      t_1_Edge AS t_10_Edge, t_11_Dist_r4 AS Dist_r4
    WHERE
      (Dist_r4.col0 = t_10_Edge.col0)
   UNION ALL
  
    SELECT
      1 AS col0,
      0 AS logica_value
  
) AS UNUSED_TABLE_NAME  ),
t_8_Dist_r5 AS (SELECT
  Dist_MultBodyAggAux_recursive_head_f6.col0 AS col0,
  MIN(Dist_MultBodyAggAux_recursive_head_f6.logica_value) AS logica_value
FROM
  t_9_Dist_MultBodyAggAux_recursive_head_f6 AS Dist_MultBodyAggAux_recursive_head_f6
GROUP BY Dist_MultBodyAggAux_recursive_head_f6.col0),
t_6_Dist_MultBodyAggAux_recursive_head_f7 AS (SELECT * FROM (
  
    SELECT
      t_7_Edge.col1 AS col0,
      ((Dist_r5.logica_value) + (1)) AS logica_value
    FROM
      t_1_Edge AS t_7_Edge, t_8_Dist_r5 AS Dist_r5
    WHERE
      (Dist_r5.col0 = t_7_Edge.col0)
   UNION ALL
  
    SELECT
      1 AS col0,
      0 AS logica_value
  
) AS UNUSED_TABLE_NAME  ),
t_5_Dist_r6 AS (SELECT
  Dist_MultBodyAggAux_recursive_head_f7.col0 AS col0,
  MIN(Dist_MultBodyAggAux_recursive_head_f7.logica_value) AS logica_value
FROM
  t_6_Dist_MultBodyAggAux_recursive_head_f7 AS Dist_MultBodyAggAux_recursive_head_f7
GROUP BY Dist_MultBodyAggAux_recursive_head_f7.col0),
t_3_Dist_MultBodyAggAux_recursive_head_f8 AS (SELECT * FROM (
  
    SELECT
      t_4_Edge.col1 AS col0,
      ((Dist_r6.logica_value) + (1)) AS logica_value
    FROM
      t_1_Edge AS t_4_Edge, t_5_Dist_r6 AS Dist_r6
    WHERE
      (Dist_r6.col0 = t_4_Edge.col0)
   UNION ALL
  
    SELECT
      1 AS col0,
      0 AS logica_value
  
) AS UNUSED_TABLE_NAME  ),
t_2_Dist_r7 AS (SELECT
  Dist_MultBodyAggAux_recursive_head_f8.col0 AS col0,
  MIN(Dist_MultBodyAggAux_recursive_head_f8.logica_value) AS logica_value
FROM
  t_3_Dist_MultBodyAggAux_recursive_head_f8 AS Dist_MultBodyAggAux_recursive_head_f8
GROUP BY Dist_MultBodyAggAux_recursive_head_f8.col0),
t_0_Dist_MultBodyAggAux_recursive_head_f9 AS (SELECT * FROM (
  
    SELECT
      Edge.col1 AS col0,
      ((Dist_r7.logica_value) + (1)) AS logica_value
    FROM
      t_1_Edge AS Edge, t_2_Dist_r7 AS Dist_r7
    WHERE
      (Dist_r7.col0 = Edge.col0)
   UNION ALL
  
    SELECT
      1 AS col0,
      0 AS logica_value
  
) AS UNUSED_TABLE_NAME  )
SELECT
  Dist_MultBodyAggAux_recursive_head_f9.col0 AS col0,
  MIN(Dist_MultBodyAggAux_recursive_head_f9.logica_value) AS logica_value
FROM
  t_0_Dist_MultBodyAggAux_recursive_head_f9 AS Dist_MultBodyAggAux_recursive_head_f9
GROUP BY Dist_MultBodyAggAux_recursive_head_f9.col0;
