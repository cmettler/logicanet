-- @!setup
create schema if not exists logica_home; create or replace table t as select unnest([10, 20]) as a; create or replace table u as select unnest([1, 2, 3]) as b;
-- @aggregate over outer columns only: which query owns it?
select a, (select sum(t.a) from u) as s from t order by a
-- @the same with the reference's decoration
select a, (select sum((case when x.unnested_pod = 0 then t.a else null end)) from u, (select unnest([0]::double[]) as unnested_pod) as x) as s from t order by a
-- @min(1) negation without and with decoration
select a, ((select min(1) from u where u.b * 10 = t.a) is null) as neg, ((select min((case when x.unnested_pod = 0 then 1 else null end)) from u, (select unnest([0]::double[]) as unnested_pod) as x where u.b * 10 = t.a) is null) as neg_decorated from t order by a
-- @count over outer only
select a, (select count(distinct t.a) from u where u.b > 5) as c, (select array_agg(t.a) from u where u.b > 5) as l from t order by a
-- @identifiers: keywords and case as column names
select 1 as "order", 2 as "Select", 3 as MyCol, 4 as "A b", 5 as col0
-- @keyword as an unquoted column alias
select 1 as order
-- @keyword as a table alias
select inner.a from t as inner
-- @quoted table alias
select "inner".a from t as "inner" order by 1
-- @struct with quoted field names
select {"order": 1, "A b": 2} as r, ({"order": 1}).order as f
-- @unnest forms
select t.a, x.unnested_pod from t, (select unnest([1, 2]) as unnested_pod) as x order by 1, 2
-- @unnest lateral of an outer column
select l.v, x.unnested_pod from (select [1, 2] as v union all select []::int[] union all select null) as l, (select unnest(l.v) as unnested_pod) as x order by 2
-- @unnest as a table function
select l.v, x.unnested_pod from (select [1, 2] as v union all select []::int[] union all select null) as l, unnest(l.v) as x(unnested_pod) order by 2
-- @union all types and positions
select * from (select 1 as a, 'x' as b union all select 2.5, 'y') as unused_table_name order by a
-- @union all by name
select * from (select 1 as a, 20 as b union all by name select 30 as b, 4 as a) order by a
-- @group by ordinal against expression
select a % 20 as k, sum(a) as s from t group by 1 order by 1
-- @group by expression text
select ((t.a) % (20)) as k, sum(a) as s from t group by ((t.a) % (20)) order by 1
-- @distinct rule without keys has no group by
select sum(a) as s, array_agg(a) as l from t where a > 100
-- @order by and limit in a cte
with c as (select a from t order by a desc limit 1) select * from c
-- @limit 0
select a from t limit 0
-- @singleton from
select 1 as x from (select 'singleton' as s) as unused_singleton where (1 = 0)
-- @select without from with where
select 1 as x where 1 = 0
-- @typed empty relation
select cast(null as double) as n, cast(null as text) as s, cast(null as struct(a double, b text[])) as r where false
-- @!state table, replaced from itself
create or replace temp table st as select 0 as n; create or replace temp table st as select n + 1 as n from st; create or replace temp table st as select n + 1 as n from st;
-- @state after two steps
select n from st
-- @stop relation read by a query
select exists(select 1 from st where n > 5) as stop, (select count(*) > 0 from st) as nonempty
-- @!named type used by a stored table
drop type if exists rec_t cascade; create type rec_t as struct(a double); create or replace table keeper as select {a: 1}::rec_t as r;
-- @!drop type cascade again, as every preamble does
drop type if exists rec_t cascade; create type rec_t as struct(a double);
-- @is the stored table still there?
select count(*) as n from keeper
-- @!sequence
create sequence if not exists eternal_logical_sequence;
-- @nextval
select nextval('eternal_logical_sequence') as a, nextval('eternal_logical_sequence') as b
-- @json text of a struct
select ROW_TO_JSON({a: 1, b: [1,2]})::varchar as j, to_json({a: 1, b: [1,2]})::varchar as k
-- @lambda syntaxes
select list_reduce([1, 2, 3], lambda a, b: a + b) as new_syntax
-- @lambda arrow
select list_reduce([1, 2, 3], (a, b) -> a + b) as arrow
-- @string_agg and group_concat
select group_concat(x) as a, string_agg(x, ',') as b, list_reduce(list(x), lambda a, b: a || b) as c from (select unnest(['a', 'b']) as x)
-- @list_reduce over an empty or null list
select list_reduce([]::int[], lambda a, b: a + b) as e
-- @list_sort
select list_sort([3, 1, null, 2]) as a, list_distinct([3, 1, 3]) as d, list_sort(list_distinct([3, 1, 3])) as u
-- @median and quantiles
select median(x) as m, quantile_cont(x, 0.5) as qc, quantile_disc(x, 0.5) as qd, approx_quantile(x, 0.5) as aq from (select unnest([3, 1, 2, 2]) as x)
-- @any_value, first non-null
select any_value(x) as a, min(x) as mn, arg_min(x, 1) as am from (select unnest([null, 3, 1]) as x)
-- @dates
select cast('2020-01-02' as date) + 3 as plus_days, cast('2020-01-02' as date) + interval 3 day as plus_interval, date_diff('day', cast('2020-01-02' as date), cast('2020-01-05' as date)) as dd, cast('2020-01-05' as date) - cast('2020-01-02' as date) as minus
-- @range of a list
select range(len(['a','b'])) as r, generate_series(0, len(['a','b']) - 1) as g
