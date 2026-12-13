create table edge as select * from (values (1,2),(2,3),(3,1),(3,4)) t(a,b); create table chain as select i as a, i+1 as b from range(1, 9) r(i);
with recursive s(it, n) as (select 0, 0 union all select it + 1, n + 1 from s where not exists (select 1 from s s2 where s2.n > 10) and it < 1000000) select max(it), max(n) from s;
