create table edge as select * from (values (1,2),(2,3),(3,1),(3,4)) t(a,b); create table chain as select i as a, i+1 as b from range(1, 9) r(i);
with recursive tc(a,b) using key (a,b) as (select a,b from chain union (select t1.a, t2.b from tc t1, recurring.tc t2 where t1.b = t2.a union select t1.a, t2.b from recurring.tc t1, tc t2 where t1.b = t2.a)) select count(*) as expect_36 from tc;
