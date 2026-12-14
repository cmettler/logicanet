#!/bin/sh
# Runs cq.py on one program under several PYTHONHASHSEED values and reports whether the output differs.
#   sh hashseed.sh <file.l> <Pred> [extra cq.py args]
f=$1; p=$2; shift 2
ref=""
for seed in 0 1 2 3 4 5 6 7; do
  h=$(PYTHONHASHSEED=$seed python -X utf8 -B cq.py "$f" --pred "$p" --stages extract,inject,eliminate --sql "$@" 2>&1 | md5sum | cut -c1-12)
  echo "seed $seed: $h"
done
