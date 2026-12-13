create table edge as select * from (values (1,2),(2,3),(3,1),(3,4)) t(a,b); create table chain as select i as a, i+1 as b from range(1, 9) r(i);
with recursive s(tag, n) as (select 'ev', 0 union (select 'od', n + 1 from s where tag = 'ev' and n < 10 union all select 'ev', n + 1 from s where tag = 'od' and n < 10)) select tag, n from s order by n;
