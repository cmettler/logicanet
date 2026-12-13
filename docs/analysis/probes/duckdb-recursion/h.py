# harness: run SQL cases against duckdb 2.0.1 CLI (and optionally python duckdb 1.5.2)
import subprocess, sys, time, json
EXE = r"D:\repos\fabricator-extension\build\release-v2\duckdb.exe"
SETUP = """CREATE TABLE e(a INT, b INT); INSERT INTO e VALUES (1,2),(2,3),(3,4),(4,1),(4,5),(5,6),(6,7),(7,8),(8,9),(9,10);
CREATE TABLE w(a INT, b INT, c INT); INSERT INTO w VALUES (1,2,7),(1,3,9),(1,6,14),(2,3,10),(2,4,15),(3,4,11),(3,6,2),(4,5,6),(5,6,9),(6,5,9),(2,1,7),(3,1,9),(6,1,14),(3,2,10),(4,2,15),(4,3,11),(6,3,2),(5,4,6);
"""
def run2(sql, timeout=20, setup=True):
    full = (SETUP if setup else "") + sql
    t = time.time()
    try:
        p = subprocess.run([EXE, "-no-agent", "-csv", ":memory:", "-c", full], capture_output=True, text=True, timeout=timeout)
        dt = time.time()-t
        out = (p.stdout.strip() + (" | STDERR: " + p.stderr.strip() if p.stderr.strip() else ""))
        return ("OK" if p.returncode == 0 else "ERR"), dt, out
    except subprocess.TimeoutExpired:
        return "TIMEOUT", timeout, ""
def run15(sql, timeout=20):
    code = "import duckdb,sys\ncon=duckdb.connect()\ncon.execute(sys.argv[1])\ntry:\n r=con.execute(sys.argv[2]).fetchall(); print('ROWS',len(r),r[:12])\nexcept Exception as ex: print('ERR', str(ex).splitlines()[0][:250]); sys.exit(1)\n"
    try:
        p = subprocess.run([sys.executable, "-I", "-c", code, SETUP, sql], capture_output=True, text=True, timeout=timeout)
        return ("OK" if p.returncode==0 else "ERR"), p.stdout.strip()[:400]
    except subprocess.TimeoutExpired:
        return "TIMEOUT", ""
def case(name, sql, timeout=20, cmp15=True, maxlen=600):
    st, dt, out = run2(sql, timeout)
    out1 = out.replace("\n", " ; ")
    print(f"### {name}\n  2.0.1 [{st} {dt:.2f}s] {out1[:maxlen]}")
    if cmp15:
        st15, out15 = run15(sql, timeout)
        print(f"  1.5.2 [{st15}] {out15.replace(chr(10),' ; ')[:maxlen]}")
    sys.stdout.flush()
