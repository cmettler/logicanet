create table edge as select * from (values (1,2),(2,3),(3,1),(3,4)) t(a,b); create table chain as select i as a, i+1 as b from range(1, 9) r(i);
with recursive tc(a,b) as (select a,b from edge union select tc.a, e.b from tc, edge e where e.a = tc.b) select count(*) from tc;
