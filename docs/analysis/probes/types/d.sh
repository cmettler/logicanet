#!/bin/sh
# usage: d.sh name [dump_types args]   -- dumps the types of progs/name.l
cd "$(dirname "$0")"
name=$1; shift
python -X utf8 -B dump_types.py progs/$name.l "$@"
