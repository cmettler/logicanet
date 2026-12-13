"""Equivalent of `logica.py <file.l> compile <Pred> <out.json>` (logica.py:228-249);
logica.py itself cannot start on Windows (tools/proposition_repl.py imports readline)."""
import sys
sys.path.insert(0, r'D:\repos\logica'); sys.dont_write_bytecode = True
from tools import run_in_terminal
run_in_terminal.Compile(sys.argv[1], sys.argv[2], sys.argv[3])
