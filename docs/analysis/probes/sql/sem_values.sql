-- @string concat with null and numbers
select ('a') || ('b') as a, ('a') || (null) as b, ('a') || (1) as c, ([1]) || ([2]) as d, ([1]::double[]) || (null) as e, (null) || ([1]) as f
-- @E strings against plain strings
select E'a\\nb' = 'a\nb' as raw_backslash_n, E'a\nb' = 'a
b' as newline, E'it''s' = 'it''s' as quote, E'a\tb' = 'a	b' as tab, length(E'a\\\\b') as l
-- @list literal casts
select [1, 2]::double[] as a, [1, 2] as b, []::double[] as c, [E'a']::text[] as d, [null]::double[] as e, [1, null, 2.5]::double[] as f
-- @empty list without cast
select [] as a
-- @struct literal and inline struct type
select {a: 1, b: E'x'} as plain, {a: 1, b: E'x'}::STRUCT(a DOUBLE, b TEXT) as typed, [{a: 1, b: E'x'}]::STRUCT(a DOUBLE, b TEXT)[] as l
-- @struct cast matches by name or position
select {b: E'x', a: 1}::STRUCT(a DOUBLE, b TEXT) as r
-- @!named type
drop type if exists t_probe cascade; create type t_probe as struct(a double, b text);
-- @named type in result
select [{a: 1, b: E'x'}]::t_probe[] as l, ({b: E'x', a: 1}::t_probe) as r, typeof([{a: 1, b: E'x'}]::t_probe[]) as ty
-- @struct field access and positional
select ({a: 1, b: {c: 2}}).b.c as x, ({col0: 1, col1: 2}).col1 as y
-- @element is 1-based; out of range and negative
select array_extract([10,20,30],  CAST(0+1 AS BIGINT)) as first, array_extract([10,20,30],  CAST(3+1 AS BIGINT)) as past, array_extract([10,20,30],  CAST(-1+1 AS BIGINT)) as zero, array_extract([10,20,30],  CAST(-2+1 AS BIGINT)) as neg, array_extract([10,20,30],  CAST(1.5+1 AS BIGINT)) as frac
-- @element on a string
select array_extract('hello',  CAST(1+1 AS BIGINT)) as c
-- @list_contains and null
select (list_contains([1, 2]::double[], 1)) as a, (list_contains([1, 2]::double[], 3)) as b, (list_contains([1, null]::double[], 3)) as c, (list_contains([1, 2]::double[], null)) as d, (list_contains(null::double[], 1)) as e
-- @range
select Range(3) as a, Range(0) as b, Range(-1) as c, Range(2.0) as d
-- @len
select LEN([1,2]) as a, LEN('héllo') as b, LEN(null::int[]) as c, LENGTH('héllo') as d
-- @array_to_string
select ARRAY_TO_STRING(['a','b'], '-') as a, ARRAY_TO_STRING([1,2], ',') as b, ARRAY_TO_STRING(['a',null,'c'], '-') as c, ARRAY_TO_STRING([]::text[], '-') as d
-- @array_concat
select ARRAY_CONCAT([1], [2,3]) as a, ARRAY_CONCAT([1], null) as b
-- @printf
select Printf('%d-%s-%.2f', 1, 'x', 2.5) as a, Printf('%s', 1.0) as b, Printf('%s', [1,2]) as c
-- @comparisons with null
select (1 = null) as a, (null = null) as b, (1 != null) as c, (null IS null) as d, (1 IS NOT null) as e, (null AND false) as f, (null OR true) as g, NOT null as h
-- @is with non-null right side
select (1 IS 1) as a
-- @case
select CASE WHEN 1 > 2 THEN 'a' WHEN 2 > 1 THEN 'b' ELSE 'c' END as a, CASE WHEN null THEN 1 ELSE 2 END as b, CASE WHEN true THEN 1 ELSE 2.5 END as c, CASE WHEN true THEN 1 ELSE 'x' END as d
-- @coalesce
select COALESCE(null, 1, 2) as a, COALESCE(null, null) as b
-- @like
select ('abc' LIKE 'a%') as a, ('abc' LIKE 'A%') as b, ('a_c' LIKE 'a\_c') as c
-- @group by literal trick
select 1 as a, E'x' as b, count(*) as n from (select unnest([1,2]) as u) group by 1 + 0, (E'x' || '')
-- @group by a literal as written
select 1 as a, count(*) as n from (select unnest([1,2]) as u) group by 1
-- @group by on double and null keys
select x, count(*) as n from (select unnest([1.0, 1, null, null, 'nan'::double, 'nan'::double]::double[]) as x) group by x order by x
-- @order by nulls
select x from (select unnest([2, null, 1]) as x) order by x
-- @order by desc nulls
select x from (select unnest([2, null, 1]) as x) order by x desc
-- @hash
select hash(cast('a' as string)) // cast(2 as ubigint) as h, CAST(hash(cast('a' as string)) // cast(2 as ubigint) AS INT64) as i, hash(cast(1 as string)) as h1, hash(cast(1.0 as string)) as h2
-- @chr ord
select Chr(cast(65 as integer)) as a, Ord('A') as b, Chr(cast(65.0 as integer)) as c
-- @timestamps
select cast('2020-01-02' as timestamp) as t, epoch_ns(cast('2020-01-02' as timestamp)) as ns, cast('2020-01-02' as timestamp) + to_microseconds(cast(1000000 * 1.5 as int64)) as plus, cast('2020-01-03' as timestamp) - cast('2020-01-02' as timestamp) as diff
-- @row_to_json
select ROW_TO_JSON({a: 1, b: [1,2], c: {d: 'x'}}) as j
-- @flatten
select flatten(array_agg(l)) as f from (select unnest([[1,2],[3]]) as l)
-- @struct equality and ordering
select ({a: 1, b: 2} = {a: 1, b: 2}) as eq, ({a: 1, b: 2} < {a: 1, b: 3}) as lt, ([1,2] < [1,3]) as ll, ({a: 1, b: 2} = {b: 2, a: 1}) as reordered
