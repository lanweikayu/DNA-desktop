#!/usr/bin/env python3
"""Exercise packaged version management without installing it or using the invoking user's HOME.

Pass a Windows distribution folder, a .deb, a staging root containing usr/local/DNA, or / on Linux.
Only tiny synthetic files are used; no image is loaded or modified.
"""
import argparse
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile


def apk(revision):
    data = io.BytesIO()
    with zipfile.ZipFile(data, 'w') as z:
        z.writestr('assets/sample.bin', b'\0\xff' + revision)
    return data.getvalue()


def run(target, temp):
    root = target
    if target.is_file():
        root = temp / 'stage'
        subprocess.run(['dpkg-deb', '-x', target, root], check=True, timeout=120)
    app = root if os.name == 'nt' else root / 'usr/local/DNA'
    python = app / 'python/python.exe' if os.name == 'nt' else sys.executable
    engine = app / 'engine/decomp_versions.py'
    server = app / 'mcp/dna_mcp_server.py'
    for file in [engine, server, app / 'engine/dna_cli.py']:
        if not file.is_file():
            raise FileNotFoundError(f'Not a version-enabled package: missing {file}')
    home = temp / 'home'
    project = home / 'DNA/DNA_acceptance'
    tree = project / 'decomp'
    for path in [tree / 'system/app', tree / 'config', project / 'input', project / 'out', home / '.DNA']:
        path.mkdir(parents=True, exist_ok=True)
    env = {'PATH': os.defpath, 'HOME': str(home), 'LC_ALL': 'C.UTF-8',
           'DNA_ENGINE': str(app / 'engine/dna_cli.py'), 'DNA_TOOLS_DIR': str(app / 'tools'),
           'PYTHONDONTWRITEBYTECODE': '1', 'PYTHONNOUSERSITE': '1', 'GIT_CONFIG_NOSYSTEM': '1'}
    if os.name == 'nt':
        env.update({k: os.environ[k] for k in ('SystemRoot', 'ComSpec', 'TMP', 'TEMP') if k in os.environ})
        env.update(USERPROFILE=str(home), LOCALAPPDATA=str(home / 'AppData/Local'),
                   APPDATA=str(home / 'AppData/Roaming'), PYTHONUTF8='1')

    def cli(action, **args):
        proc = subprocess.run([python, engine, tree, action], input=json.dumps(args),
                              env=env, cwd=home, capture_output=True, encoding='utf-8', timeout=20)
        assert proc.returncode == 0, (action, proc.stdout, proc.stderr)
        result = json.loads(proc.stdout)
        assert result['ok'], (action, result)
        return result

    def rpc(method, params):
        # New process per request: storage must be persistent, not cached in a client session.
        messages = [dict(jsonrpc='2.0', id=1, method='initialize', params={
            'protocolVersion': '2025-03-26', 'capabilities': {}, 'clientInfo': {'name': 'acceptance', 'version': '1'}}),
            dict(jsonrpc='2.0', method='notifications/initialized'),
            dict(jsonrpc='2.0', id=2, method=method, params=params)]
        proc = subprocess.run([python, '-u', server], input=''.join(json.dumps(m)+'\n' for m in messages),
                              env=env, cwd=home, capture_output=True, encoding='utf-8', timeout=30, check=True)
        answers = {r['id']: r for r in map(json.loads, proc.stdout.splitlines())}
        assert 'result' in answers[1] and 'result' in answers[2], answers
        return answers[2]['result']

    tool = 'dna_decomp_versions'
    def mcp(action, **args):
        reply = rpc('tools/call', {'name': tool, 'arguments': {'project': project.name, 'action': action, **args}})
        assert not reply.get('isError'), (action, reply)
        return json.loads(reply['content'][0]['text'])

    tools = {t['name']: t for t in rpc('tools/list', {})['tools']}
    assert tool in tools, f'{tool} is missing from packaged MCP'
    text_path, apk_path = 'system/build.prop', 'system/app/Demo.apk'
    props, package = tree / text_path, tree / apk_path
    old_text, new_text = 'ro.test=before\n', 'ro.test=after\n'
    old_apk, new_apk = apk(b'version one'), apk(b'version two')
    props.write_text(old_text)
    package.write_bytes(old_apk)
    initial_files = sorted(project.rglob('*'))
    for backend in (cli, mcp):
        assert backend('status')['initialized'] is False
        assert sorted(project.rglob('*')) == initial_files, 'status created project metadata before opt-in'
    cli('init', message='Baseline fixture')
    baseline = mcp('status')['head']
    assert baseline and cli('status')['head'] == baseline
    props.write_text(new_text)
    package.write_bytes(new_apk)
    for backend in (cli, mcp):
        status = backend('status')
        assert status['dirty'] and {f['path'] for f in status['changes']} == {text_path, apk_path}, status
    pending_patch = mcp('diff', working=True, path=text_path)['diff']
    assert '-ro.test=before' in pending_patch and '+ro.test=after' in pending_patch
    mcp('commit', message='Update fixture', reason='Test packaged version storage')
    edited = cli('status')['head']
    assert edited != baseline
    def check_log(expected):
        for backend in (cli, mcp):
            commits = backend('log')['commits']
            assert [c['hash'] for c in commits] == expected, commits
    check_log([edited, baseline])
    patch = cli('diff', base=baseline, target=edited, path=text_path)
    assert '-ro.test=before' in patch['diff'] and '+ro.test=after' in patch['diff'], patch
    binary = mcp('diff', base=baseline, target=edited, path=apk_path)
    changed = next(f for f in binary['files'] if f['path'] == apk_path)
    assert changed['old_blob'] != changed['new_blob'] and changed['old_blob'] and changed['new_blob'], changed
    assert changed['old_size'] == len(old_apk) and changed['new_size'] == len(new_apk), changed
    preview = mcp('preview', revision=baseline)['head']
    assert preview not in (baseline, edited)
    check_log([preview, edited, baseline])
    assert props.read_text() == old_text
    cli('return')
    assert props.read_text() == new_text
    cli('preview', revision=baseline)
    pending = tree / 'uncommitted.txt'
    pending.write_text('discard only with confirmation')
    props.write_text('dirty preview')
    denied = rpc('tools/call', {'name': tool, 'arguments': {'project': project.name, 'action': 'return_head'}})
    assert denied.get('isError') and pending.exists() and props.read_text() == 'dirty preview'
    mcp('return_head', confirm=True)
    assert not pending.exists() and props.read_text() == new_text
    assert not cli('status')['dirty'] and edited in [c['hash'] for c in cli('log')['commits']]
    denied = rpc('tools/call', {'name': tool, 'arguments': {'project': project.name, 'action': 'rollback', 'revision': baseline}})
    assert denied.get('isError') and props.read_text() == new_text
    mcp('rollback', revision=baseline, confirm=True)
    restored = cli('status')
    assert not restored['dirty'] and restored['head'] == baseline, restored
    check_log([baseline])
    assert props.read_text() == old_text and package.read_bytes() == old_apk
    assert not any((project / 'input').iterdir()) and not any((project / 'out').iterdir())
    # Switching workspaces must neither move the old project nor widen the sandbox.
    alt = temp / '另一处 空间'
    alt.mkdir()
    settings = home / '.DNA/settings.json'
    settings.write_text(json.dumps({'ProjectBaseDirectory': str(alt)}))
    def toolcall(name, **args):
        return rpc('tools/call', {'name': name, 'arguments': args})
    listed = json.loads(toolcall('dna_list_projects')['content'][0]['text'])
    assert listed['projects_root'] == str(alt / 'DNA') and listed['count'] == 0
    assert toolcall('dna_file_list', path=str(project))['isError']
    assert (tree / '.git').is_dir() and props.read_text() == old_text
    settings.write_text('{}')
    props.write_text('pending unsaved changes')
    for fields in ({}, {'confirm':False}, {'confirm':'true'}):
        assert toolcall(tool, project=project.name, action='delete_history', **fields)['isError']
        assert (tree / '.git').is_dir()
    assert not mcp('delete_history', confirm=True)['initialized']
    assert not (tree / '.git').exists() and props.read_text() == 'pending unsaved changes' and package.read_bytes() == old_apk
    print('PASS: shared history, text/APK diffs, rollback, workspace switch and confirmed history-only deletion')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('target', type=Path, help='Windows distribution directory, .deb, or Linux staging root')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='dna-version-acceptance-') as temp:
        run(args.target.resolve(), Path(temp))
