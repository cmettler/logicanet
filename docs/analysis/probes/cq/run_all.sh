#!/bin/sh
# Regenerates out/<program>.<Pred>.txt for the small probe programs (structures at three stages, SQL of the rule
# and of its combines; lines cut at 400 columns).  sh run_all.sh
run() { f=$1; shift; for p in "$@"; do python -X utf8 -B cq.py progs/$f.l --pred $p --stages extract,inject,eliminate --sql --no-tables 2>&1 | cut -c1-400 > out/$f.$p.txt; done; }
run a1_basic P
run b1_inline_order P
run b2_alias P
run b2b_alias_collision P
run b3_classify P
run b3b_container P
run b3c_same_sides P
run b3d_same_sides_untyped P
run b4_heads Empty Star Bare Rest Use UseRest
run b4b_rest_table UseRest
run b5_disj P
run b5b_nested_conj P
run b6_top_conj P
run c1_chain A
run c2_noninject P
run c3_values P1 P2 P3 P4 P5 P6 P7
run c4_selfinject Q
run c5_missing_arg P P2
run c6_unassigned Free P1 P2 P3 P4 P5 F G
run d1_global_done Bad Good
run d2_records P1 P2 P4 P5
run d5_user_x P6 P8
run e1_combines Neg Agg Nested OnlyIn Local Inj Two
run f1_agg A1 A3 A4 A5 A6 A7 M
run f1b_agg_nondistinct A8
run g1_errors Circ Unass Cyc Ob
run h1_unnest_order P8 P9 Dep
run h2_dup_combine Dup UserAgg
run o1_orderby_desc P
run r1_ring Test
run r1b_ring_noinject Test
python -X utf8 -B profile_cq.py D:/repos/logica/integration_tests/psql_flow_test.l Test > out/profile_psql_flow.txt 2>&1
python -X utf8 -B profile_cq.py D:/repos/logica/integration_tests/duckdb_smoothed_winmove_test.l Test > out/profile_winmove.txt 2>&1
python -X utf8 -B profile_cq.py D:/repos/logica/docs/robots/sling2.l Robot --profile > out/profile_sling2.txt 2>&1
for t in duckdb_diamond_abc_test duckdb_diamond_fixpoint_test duckdb_diamond_stop_order_test duckdb_smoothed_winmove_test duckdb_stop_test duckdb_diamond_tc_test; do
  python -X utf8 -B cq.py D:/repos/logica/integration_tests/$t.l --pred Test --brief 2>&1 | cut -c1-200 > out/brief.$t.txt
done
