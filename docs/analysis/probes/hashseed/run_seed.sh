#!/bin/sh
# T3: runs every reference dump under one PYTHONHASHSEED into <out>/seed<N>.
# Usage: sh run_seed.sh <seed> <out>   (from the repository root; <out>/seed<N> receives the dumps)
set -e
seed=$1
out="$2/seed$seed"
mkdir -p "$out"
export PYTHONHASHSEED=$seed
py() { python -X utf8 -B "$@"; }
t() { start=$(date +%s); "$@" > "$out/$step.log" 2>&1; echo "$step $(( $(date +%s) - start ))s" >> "$out/times.txt"; }
: > "$out/times.txt"
step=parse;     t py tools/reference/dump_parse.py --logica D:/repos/logica --out "$out/parse"
step=quirks;    t py tools/reference/dump_parse.py --logica D:/repos/logica --sources test/Logicanet.Syntax.Tests/Quirks --out "$out/quirks"
step=model;     t py tools/reference/dump_model.py --logica D:/repos/logica --corpora "$out" --out "$out/model"
step=types;     t py tools/reference/dump_types.py --logica D:/repos/logica --corpora "$out" --out "$out/types"
step=cq;        t py tools/reference/dump_cq.py --logica D:/repos/logica --corpora "$out" --out "$out/cq"
step=ra;        t py tools/reference/dump_ra.py --logica D:/repos/logica --corpora "$out" --out "$out/ra"
step=functions; t py tools/reference/dump_functions.py --logica D:/repos/logica --out "$out/functions"
step=results;   t py tools/reference/dump_results.py --corpora "$out" --out "$out/results"
step=results-own; t py tools/reference/dump_results.py --corpora "$out" --goals own --out "$out/results-own"
echo done >> "$out/times.txt"
