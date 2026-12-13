-- Initializing DuckDB environment.
create schema if not exists logica_home;
-- Empty record, has to have a field by DuckDB syntax.
drop type if exists logicarecord893574736 cascade; create type logicarecord893574736 as struct(nirvana numeric);
create sequence if not exists eternal_logical_sequence;


-- Logica type: logicarecord481217614
drop type if exists logicarecord481217614 cascade; create type logicarecord481217614 as struct(r logicarecord893574736);

-- Logica type: logicarecord383307722
drop type if exists logicarecord383307722 cascade; create type logicarecord383307722 as struct(a timestamp);

-- Logica type: logicarecord625776357
drop type if exists logicarecord625776357 cascade; create type logicarecord625776357 as struct(arg text, value text);

-- Logica type: logicarecord519939597
drop type if exists logicarecord519939597 cascade; create type logicarecord519939597 as struct(args text[], predicate text);

-- Logica type: logicarecord547335026
drop type if exists logicarecord547335026 cascade; create type logicarecord547335026 as struct(item text, price double, quantity double);

-- Logica type: logicarecord672603333
drop type if exists logicarecord672603333 cascade; create type logicarecord672603333 as struct(item text, more_expensive_than text[]);

-- Logica type: logicarecord943788025
drop type if exists logicarecord943788025 cascade; create type logicarecord943788025 as struct(model logicarecord519939597[], model_id double);

-- Logica type: logicarecord699137742
drop type if exists logicarecord699137742 cascade; create type logicarecord699137742 as struct(arg text, value logicarecord547335026);

-- Logica type: logicarecord851083403
drop type if exists logicarecord851083403 cascade; create type logicarecord851083403 as struct(arg logicarecord672603333, value logicarecord672603333);

-- Logica type: logicarecord251409195
drop type if exists logicarecord251409195 cascade; create type logicarecord251409195 as struct(buyer_id double, expensive_items logicarecord672603333[], items logicarecord547335026[], purchase_id double);
WITH t_2_BuyEvent AS (SELECT * FROM (
  
    SELECT
      1 AS purchase_id,
      E'Soap' AS item,
      3 AS quantity
   UNION ALL
  
    SELECT
      2 AS purchase_id,
      E'Milk' AS item,
      1 AS quantity
   UNION ALL
  
    SELECT
      3 AS purchase_id,
      E'Bread' AS item,
      2 AS quantity
   UNION ALL
  
    SELECT
      3 AS purchase_id,
      E'Coffee' AS item,
      1 AS quantity
   UNION ALL
  
    SELECT
      4 AS purchase_id,
      E'Firewood' AS item,
      5 AS quantity
   UNION ALL
  
    SELECT
      4 AS purchase_id,
      E'Soap' AS item,
      1 AS quantity
   UNION ALL
  
    SELECT
      5 AS purchase_id,
      E'Milk' AS item,
      4 AS quantity
   UNION ALL
  
    SELECT
      5 AS purchase_id,
      E'Bread' AS item,
      1 AS quantity
   UNION ALL
  
    SELECT
      5 AS purchase_id,
      E'Coffee' AS item,
      2 AS quantity
   UNION ALL
  
    SELECT
      6 AS purchase_id,
      E'Firewood' AS item,
      1 AS quantity
   UNION ALL
  
    SELECT
      6 AS purchase_id,
      E'Soap' AS item,
      3 AS quantity
   UNION ALL
  
    SELECT
      7 AS purchase_id,
      E'Milk' AS item,
      1 AS quantity
   UNION ALL
  
    SELECT
      7 AS purchase_id,
      E'Bread' AS item,
      2 AS quantity
   UNION ALL
  
    SELECT
      7 AS purchase_id,
      E'Coffee' AS item,
      1 AS quantity
   UNION ALL
  
    SELECT
      8 AS purchase_id,
      E'Firewood' AS item,
      5 AS quantity
   UNION ALL
  
    SELECT
      8 AS purchase_id,
      E'Soap' AS item,
      1 AS quantity
  
) AS UNUSED_TABLE_NAME  ),
t_3_Items AS (SELECT * FROM (
  
    SELECT
      E'Soap' AS item,
      20 AS price
   UNION ALL
  
    SELECT
      E'Milk' AS item,
      10 AS price
   UNION ALL
  
    SELECT
      E'Bread' AS item,
      5 AS price
   UNION ALL
  
    SELECT
      E'Coffee' AS item,
      7 AS price
   UNION ALL
  
    SELECT
      E'Firewood' AS item,
      15 AS price
  
) AS UNUSED_TABLE_NAME  ),
t_8_MoreExpensiveThan AS (SELECT
  t_9_Items.item AS col0,
  ARRAY_AGG(t_10_Items.item order by t_10_Items.item) AS logica_value
FROM
  t_3_Items AS t_9_Items, t_3_Items AS t_10_Items
WHERE
  (t_9_Items.price > t_10_Items.price)
GROUP BY t_9_Items.item),
t_17_Buyer AS (SELECT * FROM (
  
    SELECT
      11 AS buyer_id,
      1 AS purchase_id
   UNION ALL
  
    SELECT
      12 AS buyer_id,
      2 AS purchase_id
   UNION ALL
  
    SELECT
      13 AS buyer_id,
      3 AS purchase_id
   UNION ALL
  
    SELECT
      14 AS buyer_id,
      4 AS purchase_id
   UNION ALL
  
    SELECT
      12 AS buyer_id,
      5 AS purchase_id
   UNION ALL
  
    SELECT
      13 AS buyer_id,
      6 AS purchase_id
   UNION ALL
  
    SELECT
      14 AS buyer_id,
      7 AS purchase_id
   UNION ALL
  
    SELECT
      11 AS buyer_id,
      8 AS purchase_id
  
) AS UNUSED_TABLE_NAME  ),
t_0_Purchase AS (SELECT
  Buyer.purchase_id AS purchase_id,
  (SELECT
  ARRAY_AGG((CASE WHEN x_23.unnested_pod = 0 THEN {arg: BuyEvent.item, value: {item: BuyEvent.item, quantity: BuyEvent.quantity, price: Items.price}} ELSE NULL END).value order by (CASE WHEN x_23.unnested_pod = 0 THEN {arg: BuyEvent.item, value: {item: BuyEvent.item, quantity: BuyEvent.quantity, price: Items.price}} ELSE NULL END).arg) AS logica_value
FROM
  t_2_BuyEvent AS BuyEvent, t_3_Items AS Items, (select unnest([0]::double[]) as unnested_pod) as x_23
WHERE
  (BuyEvent.purchase_id = Buyer.purchase_id) AND
  (Items.item = BuyEvent.item)) AS items,
  (SELECT
  ARRAY_AGG((CASE WHEN x_42.unnested_pod = 0 THEN {arg: {item: MoreExpensiveThan.col0, more_expensive_than: MoreExpensiveThan.logica_value}, value: {item: MoreExpensiveThan.col0, more_expensive_than: MoreExpensiveThan.logica_value}} ELSE NULL END).value order by (CASE WHEN x_42.unnested_pod = 0 THEN {arg: {item: MoreExpensiveThan.col0, more_expensive_than: MoreExpensiveThan.logica_value}, value: {item: MoreExpensiveThan.col0, more_expensive_than: MoreExpensiveThan.logica_value}} ELSE NULL END).arg) AS logica_value
FROM
  t_8_MoreExpensiveThan AS MoreExpensiveThan, (select unnest((SELECT
    ARRAY_AGG((CASE WHEN x_84.unnested_pod = 0 THEN {arg: t_13_BuyEvent.item, value: {item: t_13_BuyEvent.item, quantity: t_13_BuyEvent.quantity, price: t_14_Items.price}} ELSE NULL END).value order by (CASE WHEN x_84.unnested_pod = 0 THEN {arg: t_13_BuyEvent.item, value: {item: t_13_BuyEvent.item, quantity: t_13_BuyEvent.quantity, price: t_14_Items.price}} ELSE NULL END).arg) AS logica_value
  FROM
    t_2_BuyEvent AS t_13_BuyEvent, t_3_Items AS t_14_Items, (select unnest([0]::double[]) as unnested_pod) as x_84
  WHERE
    (t_13_BuyEvent.purchase_id = Buyer.purchase_id) AND
    (t_14_Items.item = t_13_BuyEvent.item))) as unnested_pod) as x_39, (select unnest([0]::double[]) as unnested_pod) as x_42
WHERE
  (MoreExpensiveThan.col0 = x_39.unnested_pod.item)) AS expensive_items,
  Buyer.buyer_id AS buyer_id
FROM
  t_17_Buyer AS Buyer ORDER BY purchase_id, items, expensive_items, buyer_id)
SELECT
  Purchase.*
FROM
  t_0_Purchase AS Purchase;
