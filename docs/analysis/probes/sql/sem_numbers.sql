-- @int literal types
select 1 as i, 2147483647 as imax, 2147483648 as big, 2.50 as dec, 1e3 as dbl, .5 as half, 1. as dot, -3 as neg, 12345678901234567890 as huge
-- @int overflow on +
select 2147483647 + 1 as r
-- @int overflow on *
select 100000 * 100000 as r
-- @bigint overflow
select 9223372036854775807 + 1 as r
-- @division of integers
select (7) / (2) as a, (6) / (3) as b, (-7) / (2) as c, 7 // 2 as d
-- @division by zero
select (1) / (0) as a, (1.5) / (0) as b, (1e0) / (0) as c, (0) / (0) as d
-- @modulo
select (7) % (3) as a, (-7) % (3) as b, (7.5) % (2) as c, (7) % (0) as d
-- @decimal arithmetic
select (0.1) + (0.2) as a, (0.1) * (0.2) as b, (1.10) - (0.1) as c, (0.1) + (1) as d, (0.1) + (1e0) as e
-- @decimal division
select (1.0) / (3) as a, (1) / (3) as b, (2.50) / (0.5) as c
-- @decimal overflow in multiplication
select (1234567890.1234567890) * (1234567890.1234567890) * (1234567890.1234567890) as r
-- @pow
select POW(2, 10) as a, POW(2, 0.5) as b, POW(-8, 1.0/3) as c, POW(0, 0) as d, POW(2, -1) as e
-- @sum types
select sum(x) as s, avg(x) as a, min(x) as mn, count(distinct x) as c from (select unnest([1,2,3]) as x)
-- @sum of double list
select sum(x) as s, avg(x) as a, max(x) as mx from (select unnest([1,2,3]::double[]) as x)
-- @sum over nothing
select sum(x) as s, min(x) as mn, count(distinct x) as c, array_agg(x) as l, avg(x) as a from (select unnest([1,2,3]) as x) where x > 5
-- @unary minus and not
select - 3 as a, - (2.5) as b, NOT (1 > 2) as c, - - 3 as d
-- @comparison int with double and decimal
select (1 = 1.0) as a, (1 = 1e0) as b, (0.1 + 0.2 = 0.3) as c, (0.1e0 + 0.2e0 = 0.3e0) as d
-- @decimal to varchar
select (.5)::varchar as a, (0.5)::varchar as b, (2.50)::varchar as c, CAST(1e0 AS TEXT) as d, CAST(1 AS TEXT) as e, CAST(1.5e0 AS TEXT) as f, CAST(1e20 AS TEXT) as g, CAST(0.1e0+0.2e0 AS TEXT) as h, CAST(1e-7 AS TEXT) as i
-- @casts
select CAST(1.5 AS INT64) as a, CAST(2.5 AS INT64) as b, CAST(-1.5 AS INT64) as c, CAST('12' AS INT64) as d, CAST(1.9e0 AS INT64) as e, CAST(3 AS DOUBLE) as f, CAST(true AS INT64) as g, CAST(-1 AS UINT64) as h
-- @least greatest
select LEAST(1, 2.5, null) as a, GREATEST(1, 2.5, null) as b, LEAST('a', 'B') as c
-- @ln
select LN(1) as a, LN(0) as b, LN(-1) as c
