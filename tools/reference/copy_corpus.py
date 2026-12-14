"""Copies the Logica programs, tutorials, examples and integration tests of a reference checkout into corpus/logica.

What is copied, with its directory structure (so that imports such as `import lib.closure.TC` resolve against the
copy as they do against the checkout):

  integration_tests/                          every file: programs, golden outputs, the run_tests.py drivers, data
  type_inference/research/integration_tests/  every file
  lib/                                        every file (the library programs import)
  tutorial/                                   every file (the tutorial notebooks)
  examples/                                   every file (programs, notebooks, scripts, READMEs)
  docs/robots/*.l                             the robot programs of the website
  docs/syntax.md, docs/learn/logica.md, docs/index_old.md

Not copied: the reference implementation (compiler, parser, Socrates, the type inference's Python), the website's
assets, the robot game's levels and archive. Text files are written with LF line endings (a Windows checkout has
CRLF; both parsers read them Python-style, turning CRLF into LF); everything else byte for byte.

Run from the repository root with Python 3.12:
    python -X utf8 -B tools/reference/copy_corpus.py --logica D:/repos/logica --out corpus/logica
"""
import argparse
import os
import shutil
import subprocess
import sys

TREES = ['integration_tests', 'type_inference/research/integration_tests', 'lib', 'tutorial', 'examples']
FILES = ['docs/syntax.md', 'docs/learn/logica.md', 'docs/index_old.md']
GLOBS = [('docs/robots', '.l')]
SKIP = {'__pycache__', '.ipynb_checkpoints'}


def Text(data):
  if b'\0' in data:
    return False
  try:
    data.decode('utf-8')
    return True
  except UnicodeDecodeError:
    return False


def Copy(source, target):
  with open(source, 'rb') as f:
    data = f.read()
  if Text(data):
    data = data.replace(b'\r\n', b'\n')
  os.makedirs(os.path.dirname(target), exist_ok=True)
  with open(target, 'wb') as f:
    f.write(data)


def main():
  ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
  ap.add_argument('--logica', default=r'D:\repos\logica')
  ap.add_argument('--out', default='corpus/logica')
  args = ap.parse_args()
  root = os.path.abspath(args.logica)
  out = os.path.abspath(args.out)
  if os.path.isdir(out):
    # Keep the README written by hand; everything else is the copy.
    for entry in os.listdir(out):
      if entry != 'README.md':
        path = os.path.join(out, entry)
        shutil.rmtree(path) if os.path.isdir(path) else os.remove(path)
  count = 0
  for tree in TREES:
    for directory, subdirectories, files in os.walk(os.path.join(root, tree)):
      subdirectories[:] = sorted(d for d in subdirectories if d not in SKIP)
      for name in sorted(files):
        if name.endswith('.pyc'):
          continue
        source = os.path.join(directory, name)
        Copy(source, os.path.join(out, os.path.relpath(source, root)))
        count += 1
  for relative in FILES:
    Copy(os.path.join(root, relative), os.path.join(out, relative))
    count += 1
  for directory, extension in GLOBS:
    for name in sorted(os.listdir(os.path.join(root, directory))):
      if name.endswith(extension):
        Copy(os.path.join(root, directory, name), os.path.join(out, directory, name))
        count += 1
  commit = subprocess.run(['git', '-C', root, 'rev-parse', 'HEAD'], capture_output=True, text=True).stdout.strip()
  print(f'{count} files from {root} at {commit} into {out}')


if __name__ == '__main__':
  sys.exit(main())
