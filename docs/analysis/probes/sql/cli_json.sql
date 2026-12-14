.mode json
select 1 as a, 1.5::double as d, 'x''y' as s, [1,2]::double[] as l, {a: 1, b: 'z'} as r, null as n, 'nan'::double as nan, 'inf'::double as inf, timestamp '2020-01-02 03:04:05' as t, 12345678901234567890::hugeint as h, 1.10::decimal(10,2) as dec, [{a:1,b:[1.0,2.5]}] as lr, true as b, 1e300 as big, 0.1+0.2 as f, 1.0::double as one, date '2020-01-01' as dt;
.mode jsonlines
select 1 as a, [1,2]::double[] as l, {a: 1, b: 'z'} as r, 'a
b' as multi;
select 1 where false;
.print MARK
describe select 1 as a, [1,2]::double[] as l, {a: 1, b: 'z'} as r;
