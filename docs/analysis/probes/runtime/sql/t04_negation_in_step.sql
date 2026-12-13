create table edge as select * from (values (1,2),(2,3),(3,1),(3,4)) t(a,b); create table chain as select i as a, i+1 as b from range(1, 9) r(i);
with recursive r(a) as (select 1 union select e.b from r, edge e where e.a = r.a and not exists (select 1 from r r2 where r2.a = e.b)) select * from r order by a;
