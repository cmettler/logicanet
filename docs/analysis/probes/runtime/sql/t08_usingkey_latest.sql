create table edge as select * from (values (1,2),(2,3),(3,1),(3,4)) t(a,b); create table chain as select i as a, i+1 as b from range(1, 9) r(i);
with recursive s(k, it, n) using key (k) as (select 1, 0, 0 union select k, it + 1, n + 1 from s where n <= 10) select * from s;
