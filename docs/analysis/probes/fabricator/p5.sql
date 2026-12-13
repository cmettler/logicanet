CREATE TABLE edges AS SELECT range AS src, range + 1 AS dst FROM range(50);
CREATE MACRO tc_tpl() AS '
{% exec %}CREATE TEMP TABLE tc AS SELECT src, dst FROM edges{% endexec %}
{% exec %}CREATE TEMP TABLE delta AS SELECT * FROM tc{% endexec %}
{% for i in (1..200) %}
{% exec %}CREATE OR REPLACE TEMP TABLE nxt AS SELECT DISTINCT d.src, e.dst FROM delta d JOIN edges e ON d.dst = e.src EXCEPT SELECT * FROM tc{% endexec %}
{% query c %}SELECT count(*) AS k FROM nxt{% endquery %}
{% if c[0].k == 0 %}{% break %}{% endif %}
{% exec %}INSERT INTO tc SELECT * FROM nxt{% endexec %}
{% exec %}CREATE OR REPLACE TEMP TABLE delta AS SELECT * FROM nxt{% endexec %}
{% endfor %}
SELECT * FROM {{ publish(''tc'') }}';
.timer on
SELECT count(*) FROM fluid_replacement_query(tc_tpl());
SELECT count(*) FROM fluid_replacement_query(tc_tpl());
SELECT count(*) FROM fluid_replacement_query(tc_tpl());
-- 200 trivial statements on the pinned connection at bind
SELECT * FROM fluid_replacement_query('{% for i in (1..200) %}{% query c %}SELECT 1 AS k{% endquery %}{% endfor %}SELECT 1 AS done');
SELECT * FROM fluid_replacement_query('{% for i in (1..200) %}{% query c %}SELECT 1 AS k{% endquery %}{% endfor %}SELECT 1 AS done');
-- boundary cost: 10M rows direct vs through a publication
SELECT sum(n) FROM fluid_replacement_query('SELECT range AS n FROM range(10000000)');
SELECT sum(n) FROM fluid_replacement_query('{% exec %}CREATE TEMP TABLE big AS SELECT range AS n FROM range(10000000){% endexec %}SELECT * FROM {{ publish(''big'') }}');
SELECT sum(n) FROM fluid_replacement_query('{% exec %}CREATE TEMP TABLE big AS SELECT range AS n FROM range(10000000){% endexec %}SELECT 1 AS n');
