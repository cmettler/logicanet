CREATE TABLE edges AS SELECT range AS src, range + 1 AS dst FROM range(50);
SELECT fabricator_host_exec('CREATE OR REPLACE VIEW lv AS SELECT * FROM edges WHERE src < 3') AS affected;
SELECT count(*) AS lv_rows FROM lv;
SELECT fabricator_host_exec('CREATE OR REPLACE MACRO lp(k) AS TABLE SELECT * FROM edges WHERE src < k') AS affected;
SELECT count(*) AS lp_rows FROM lp(10);
-- same statement: creating and reading in one statement
SELECT count(*) FROM fluid_replacement_query('{% exec %}CREATE OR REPLACE VIEW lv3 AS SELECT 1 AS a{% endexec %}SELECT * FROM lv3');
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
CREATE VIEW closure_v AS SELECT * FROM fluid_replacement_query(tc_tpl());
SELECT count(*) FROM closure_v;
SELECT count(*) FROM closure_v WHERE src = 0;
SELECT a.src, count(*) FROM closure_v a JOIN closure_v b ON a.dst = b.src WHERE a.src = 0 GROUP BY 1;
