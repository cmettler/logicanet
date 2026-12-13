create table edge as select * from (values (1,2),(2,3),(3,1),(3,4)) t(a,b); create table chain as select i as a, i+1 as b from range(1, 9) r(i);
with recursive s(it, a, b, c) as (
  select 0, null::double, null::double, null::double
  union all
  select it + 1, a2, b2, c2 from (
    select it, a2, b2, (select max(v) from (select b2 + 1 as v) where v is not null) as c2 from (
      select it, a2, (select max(v) from (select a2 + 1 as v) where v is not null) as b2 from (
        select it, (select max(v) from (select 0 as v union all select c + 1 where c is not null)) as a2 from s))) where it < 10)
select * from s order by it desc limit 1;
