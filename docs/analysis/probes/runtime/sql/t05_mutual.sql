create table edge as select * from (values (1,2),(2,3),(3,1),(3,4)) t(a,b); create table chain as select i as a, i+1 as b from range(1, 9) r(i);
with recursive ev(n) as (select 0 union select od.n + 1 from od where od.n < 10), od(n) as (select ev.n + 1 from ev where ev.n < 10) select * from ev order by n;
