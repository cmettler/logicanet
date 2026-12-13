CREATE TABLE edges AS SELECT range AS src, range + 1 AS dst FROM range(50);
CREATE TABLE runs(i INTEGER);
CREATE MACRO tc_tpl2() AS '
{% exec %}CREATE TEMP TABLE tc AS SELECT src, dst FROM edges{% endexec %}
{% exec %}CREATE TEMP TABLE delta AS SELECT * FROM tc{% endexec %}
{% for i in (1..200) %}
{% exec %}CREATE OR REPLACE TEMP TABLE nxt AS SELECT DISTINCT d.src, e.dst FROM delta d JOIN edges e ON d.dst = e.src EXCEPT SELECT * FROM tc{% endexec %}
{% query c %}SELECT count(*) AS k FROM nxt{% endquery %}
{% if c[0].k == 0 %}{% break %}{% endif %}
{% exec %}INSERT INTO tc SELECT * FROM nxt{% endexec %}
{% exec %}CREATE OR REPLACE TEMP TABLE delta AS SELECT * FROM nxt{% endexec %}
{% endfor %}
SELECT * FROM tc';
.timer on
SELECT count(*), max(dst-src) FROM fluid_query(tc_tpl2(), 'null');
SELECT count(*), max(dst-src) FROM fluid_query(tc_tpl2(), 'null');
SELECT count(*) FROM fluid_query(tc_tpl2(), 'null') WHERE src = 0;
-- how often does the template run? count renders via a committed side effect
SELECT * FROM fluid_query('{% exec %}INSERT INTO runs VALUES (1){% endexec %}SELECT 1 AS x', 'null');
SELECT count(*) AS renders_for_one_select FROM runs;
EXPLAIN SELECT * FROM fluid_query('{% exec %}INSERT INTO runs VALUES (1){% endexec %}SELECT 1 AS x', 'null');
SELECT count(*) AS renders_after_explain FROM runs;
