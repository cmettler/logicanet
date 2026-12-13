create table edge as select * from (values (1,2),(2,3),(3,1),(3,4)) t(a,b); create table chain as select i as a, i+1 as b from range(1, 9) r(i);
with recursive d(n, dist) as (select 1, 0 union select e.b, min(d.dist + 1) from d, edge e where e.a = d.n and d.dist < 6 group by e.b) select n, min(dist) from d group by n order by n;
