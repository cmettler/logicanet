-- @S1 Sort
select list_sort([3, 1, 2]::double[]) as a, list_sort([E'b', E'a']::text[]) as b
-- @S2 Median
select median(x) as m, quantile_disc(x, 0.5) as qd from (select unnest([3, 1, 2, 2]::double[]) as x)
-- @S2 Median of an even count
select median(x) as m, quantile_disc(x, 0.5) as qd from (select unnest([1, 2, 3, 10]::double[]) as x)
-- @S3 DateAddDay
select CAST(E'2020-01-02' AS DATE) + CAST(3 AS INTEGER) as d, CAST(CAST(E'2020-01-02' AS DATE) + CAST(3 AS INTEGER) AS VARCHAR) as t
-- @S4 DateDiffDay
select date_diff('day', CAST(E'2020-01-02' AS DATE), CAST(E'2020-01-05' AS DATE)) as d
-- @S5 SomeValue
select any_value(x) as a from (select unnest([null, 3, 1]::double[]) as x)
-- @S6 RangeOf
select range(len([E'a', E'b']::text[])) as r
-- @S7 Unique
select list_sort(list_distinct([3, 1, 3]::double[])) as u
-- @S8 TimestampAddDays
select cast(E'2020-01-02' as timestamp) + to_days(CAST(3 AS INTEGER)) as t
-- @S9 ++= over strings, lists and nothing
select list_reduce(list(x), lambda a, b: a || b) as s, (select list_reduce(list(l), lambda a, b: a || b) from (select unnest([[1], [2, 3]]) as l)) as ls, (select list_reduce(list(y), lambda a, b: a || b) from (select unnest([E'a']) as y) where y = E'z') as nothing from (select unnest([E'a', E'b']::text[]) as x)
-- @S15 Range of a DOUBLE
select range(CAST(2.0 AS BIGINT)) as a, range(CAST(x AS BIGINT)) as b, range(CAST(3 AS BIGINT)) as c from (select unnest([2]::double[]) as x)
-- @D7 mappings
select bool_or(x > 2) as lor, bool_and(x > 2) as land from (select unnest([3, 1]) as x)
-- @D7 scalar mappings
select regexp_matches(E'ab12', E'[0-9]') as rc, (7) // (2) as div, CAST(to_json({p: 1}) AS VARCHAR) as tjs, json_extract_string(E'{"p": "x"}', E'$.p') as jes, strptime(E'2020-01-02', E'%Y-%m-%d') as pt, strftime(cast(E'2020-01-02' as timestamp), E'%Y') as ft, date_trunc(E'day', cast(E'2020-01-02 03:04:05' as timestamp)) as dt
