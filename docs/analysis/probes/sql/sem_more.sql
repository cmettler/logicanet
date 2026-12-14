-- @keyword field names in a struct literal
select {from: 1, to: 2} as r
-- @keyword field access
select ({"from": 1}).from as a, ({"from": 1})."from" as b
-- @keyword field names in a struct type
select {"from": 1, "to": 2}::STRUCT("from" DOUBLE, "to" DOUBLE) as r
-- @struct type with unquoted keyword
select {"from": 1}::STRUCT(from DOUBLE) as r
-- @positional field names
select {col0: 5, logica_value: 1} as r, ({col0: 5}).col0 as f
-- @star of a struct
select {col0: 5, b: 1}.* 
-- @star of a table alias and row value
select t.*, t as whole from (select 1 as a, 'x' as b) as t
-- @!tables for bag comparison
create or replace temp table b1 as select * from (values (1, 'a', [1.0]), (1, 'a', [1.0]), (null, 'b', null)) v(x, y, z); create or replace temp table b2 as select * from (values (null, 'b', null), (1, 'a', [1.0]), (1, 'a', [1.0])) v(x, y, z); create or replace temp table b3 as select * from (values (null, 'b', null), (1, 'a', [1.0])) v(x, y, z); create or replace temp table e1 as select 1 as x where false; create or replace temp table e2 as select 1 as x where false;
-- @bag equality by except all: equal bags
select not exists ((select * from b1 except all select * from b2) union all (select * from b2 except all select * from b1)) as equal
-- @bag equality by except all: one duplicate less
select not exists ((select * from b1 except all select * from b3) union all (select * from b3 except all select * from b1)) as equal
-- @bag equality by except all: empty and empty
select not exists ((select * from e1 except all select * from e2) union all (select * from e2 except all select * from e1)) as equal
-- @the reference's comparison: sorted lists of rows
select (select array_agg(b1 order by b1) from b1) = (select array_agg(b2 order by b2) from b2) as equal_lists, (select array_agg(e1 order by e1) from e1) = (select array_agg(e2 order by e2) from e2) as empty_lists, (select array_agg(b1 order by b1) from b1) = (select array_agg(b3 order by b3) from b3) as fewer
-- @the reference's comparison with a NULL column
select (select array_agg(b1 order by b1) from b1 where x is null) = (select array_agg(b2 order by b2) from b2 where x is null) as null_rows
-- @!a macro instead of CREATE TEMP FUNCTION
create or replace temp macro F(x) as (((((x) * (2))) + (1)))
-- @macro call
select F(3) as a, F(1.5) as b, F(x := 2) as c
-- @modulo by zero under the old setting
select 7 % 0 as a
