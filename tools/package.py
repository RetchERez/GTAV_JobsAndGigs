"""Builds dist/JobsAndGigs-<version>.zip. Contains only this mod's own files, laid out so the scripts folder can be copied as it is.

README.txt is made from README.md every time, so the two can't drift apart.
Usage: python tools/package.py
"""
import os
import re
import subprocess
import textwrap
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, 'src')
WIDTH = 78


def plain(s):
    s = re.sub(r'\[([^\]]+)\]\(([^)]+)\)', r'\1 (\2)', s)
    return s.replace('**', '').replace('`', '')


def wrap(s, first='', rest=''):
    return textwrap.wrap(plain(s), WIDTH, initial_indent=first, subsequent_indent=rest, break_long_words=False, break_on_hyphens=False)


def readme_text():
    out, rows = [], []
    with open(os.path.join(ROOT, 'README.md'), encoding='utf-8') as f:
        lines = f.read().splitlines() + ['']
    # The changelog goes at the end of README.txt, one heading level down.
    with open(os.path.join(ROOT, 'CHANGELOG.md'), encoding='utf-8') as f:
        lines += ['#' + l if l.startswith('#') else l for l in f.read().splitlines()] + ['']
    for line in lines:
        line = line.replace('The full list is in [CHANGELOG.md](CHANGELOG.md).', 'The full list is in the changelog at the end of this file.')
        if line.startswith('|'):
            rows.append([c.strip() for c in line.strip('|').split('|')])
            continue
        if rows:
            head, body = rows[0], rows[2:]
            for r in body:
                out.append('  ' + plain(r[0]))
                for name, cell in zip(head[1:], r[1:]):
                    label = name + ': ' if name in ('Controller', 'Keyboard') else ''
                    out += wrap(label + cell, '      ', '      ')
            rows = []
        if line.startswith('# '):
            t = line[2:].upper()
            out += [t, '=' * len(t)]
        elif line.startswith('#### '):
            out += ['', line[5:] + ':']
        elif line.startswith('### '):
            t = line[4:]
            out += ['', t, '~' * len(t)]
        elif line.startswith('## '):
            t = line[3:].upper()
            out += ['', t, '-' * len(t)]
        elif line.startswith('- '):
            out += wrap(line[2:], ' - ', '   ')
        elif re.match(r'\d+\. ', line):
            n, t = line.split(' ', 1)
            out += wrap(t, n + ' ', '   ')
        else:
            out += wrap(line) if line else ['']
    text = re.sub(r'\n{3,}', '\n\n', '\n'.join(out)).strip() + '\n'
    text = re.sub(r'(-{3,})\n\n', r'\1\n', text)
    return text.replace('\n', '\r\n')


def main():
    version = re.search(r'<Version>([^<]+)</Version>', open(os.path.join(SRC, 'JobsAndGigs.csproj'), encoding='utf-8').read()).group(1)
    # No deploy, and no debug information: that would carry the build machine's folder names.
    subprocess.run(['dotnet', 'build', SRC, '-c', 'Release', '-p:GtaVDir=', '-p:DebugType=none', '-p:DebugSymbols=false', '--no-incremental', '-v', 'q', '-nologo'], check=True)
    files = {
        'README.txt': readme_text().encode('utf-8'),
        'scripts/JobsAndGigs.dll': os.path.join(SRC, 'bin', 'Release', 'net48', 'JobsAndGigs.dll'),
        'scripts/JobsAndGigs.ini': os.path.join(SRC, 'JobsAndGigs.ini'),
        'scripts/JobsAndGigs/stops.dat': os.path.join(SRC, 'Content', 'stops.dat'),
    }
    lang = os.path.join(SRC, 'Content', 'lang')
    for name in sorted(os.listdir(lang)):
        files['scripts/JobsAndGigs/lang/' + name] = os.path.join(lang, name)
    os.makedirs(os.path.join(ROOT, 'dist'), exist_ok=True)
    target = os.path.join(ROOT, 'dist', 'JobsAndGigs-%s.zip' % version)
    with zipfile.ZipFile(target, 'w', zipfile.ZIP_DEFLATED) as z:
        for name, what in files.items():
            if isinstance(what, bytes):
                z.writestr(name, what)
            else:
                z.write(what, name)
    print('Packaged', target)


if __name__ == '__main__':
    main()
