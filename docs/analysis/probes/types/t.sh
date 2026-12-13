#!/bin/sh
# usage: t.sh name [dump_types args] < program   -- writes progs/name.l and dumps its types
cd "$(dirname "$0")"
name=$1; shift
cat > progs/$name.l
python -X utf8 -B dump_types.py progs/$name.l "$@"
