"""Smoke candidate services with disposable data on the isolated rehearsal runner."""
import hashlib
import importlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import urllib.request
import uuid


def smoke_api(bootstrap):
    live = importlib.import_module('live-smoke')
    live.validate_target = lambda target: None
    client = live.Client('https://localhost:8443')
    auth = bootstrap['ServerDeployment']['InitialSupervisor']
    live.expect('candidate health', client.request('GET', '/health'), 200)
    live.expect('candidate anonymous Web session', client.request('GET', '/api/v1/auth/web/session'), 401)
    password = auth['Password']

    def login():
        return live.expect('candidate Web login', client.request('POST', '/api/v1/auth/web/login',
                           {'email': auth['Email'], 'password': password}, client.csrf()), 200)

    if login().get('mustChangePassword'):
        new_password = 'Rg2!' + uuid.uuid4().hex
        live.expect('fixture password change', client.request('POST', '/api/v1/auth/forced-password-change',
                    {'username': auth['Email'], 'currentPassword': password, 'newPassword': new_password,
                     'confirmPassword': new_password, 'operationId': str(uuid.uuid4())}), 204)
        password = new_password
        client.cookies.clear()
        login()
    live.expect('candidate project list via SQL', client.request('GET', '/api/v1/projects?limit=1'), 200)

    storage = bootstrap['MinioStorage']
    host = 'https://localhost:9443'
    object_url = f"{host}/{storage['BucketName']}/release-rehearsal/{uuid.uuid4().hex}"
    ca = '/opt/roadguard/roadguard-lan-ca.crt'
    origin = 'https://10.77.0.1:8443'
    with tempfile.NamedTemporaryFile() as upload:
        body = b'RoadGuard phase 2 rehearsal'
        upload.write(body)
        upload.flush()
        put = subprocess.run([
            'curl', '--config', '-', '--silent', '--show-error', '--fail', '--max-time', '20',
            '--cacert', ca, '--aws-sigv4', 'aws:amz:us-east-1:s3', '--upload-file', upload.name,
            '--header', f'Origin: {origin}', '--dump-header', '-', '--output', '/dev/null', object_url,
        ], input=f'user = "{storage["AccessKey"]}:{storage["SecretKey"]}"\n', text=True,
            capture_output=True, check=True)
        headers = dict(line.lower().split(':', 1) for line in put.stdout.splitlines() if ':' in line)
        assert headers.get('etag', '').strip() == '"' + hashlib.md5(body, usedforsecurity=False).hexdigest() + '"'
        assert headers.get('access-control-allow-origin', '').strip() == origin
        exposed = {header.strip() for header in headers.get('access-control-expose-headers', '').split(',')}
        assert 'etag' in exposed
    status = subprocess.check_output([
        'curl', '--silent', '--show-error', '--max-time', '20', '--cacert', ca,
        '--output', '/dev/null', '--write-out', '%{http_code}', object_url,
    ], text=True)
    assert status == '403', f'Anonymous storage download: HTTP {status}'
    print('PASS TLS storage PUT, browser-readable ETag header and private object')


def smoke_ai(admission):
    from src.api.be_worker_runner import FFmpegMedia

    token = Path(os.environ['ROADGUARD_WORKER_TOKEN_FILE']).read_text().strip()

    def call(path, method='GET', data=None, **headers):
        request = urllib.request.Request('http://127.0.0.1:8999/internal/v1/jobs' + path, data=data,
                                         method=method, headers={'Authorization': 'Bearer ' + token, **headers})
        with urllib.request.urlopen(request, timeout=20) as response:
            return json.load(response)

    with tempfile.TemporaryDirectory() as directory:
        clip = Path(directory) / 'fixture.mp4'
        subtitle = Path(directory) / 'fixture.srt'
        subtitle.write_text('1\n00:00:00,000 --> 00:00:02,000\n[latitude: 10.5] [longitude: 106.5]\n\n')
        subprocess.run([
            'ffmpeg', '-nostdin', '-loglevel', 'error', '-f', 'lavfi', '-i', 'color=gray:s=320x192:r=4:d=2',
            '-i', str(subtitle), '-c:v', 'libx264', '-threads', '1', '-pix_fmt', 'yuv420p',
            '-c:s', 'mov_text', str(clip),
        ], check=True)
        telemetry = subprocess.check_output([
            'ffmpeg', '-nostdin', '-loglevel', 'error', '-i', str(clip), '-map', '0:s:0', '-f', 'srt', '-',
        ])
        width, height, duration, _ = FFmpegMedia(Path('/usr/bin/ffmpeg'), Path('/usr/bin/ffprobe')).probe(clip, lambda: None)
        video = clip.read_bytes()
    admission.update(contractVersion='rg-ai-worker-v2', preprocessingVersion='ffmpeg-pts-v1',
                     configVersion='ft95-cpu-v1', inputWidth=width, inputHeight=height,
                     inputDurationMs=duration, inputBytes=len(video), inputSha256=hashlib.sha256(video).hexdigest(),
                     telemetryInput={'outcome': 'EXTRACTED_VALID', 'streamIndex': 1, 'extractorVersion': 'be-ffmpeg-dji-v1',
                                     'bytes': len(telemetry), 'sha256': hashlib.sha256(telemetry).hexdigest()})
    attempt = '/' + admission['attemptId']
    assert call('', 'POST', json.dumps(admission).encode(), **{'Content-Type': 'application/json'})['state'] == 'AWAITING_INPUT'
    call(attempt + '/input', 'PUT', video, **{'X-Content-SHA256': admission['inputSha256']})
    call(attempt + '/telemetry-input', 'PUT', telemetry, **{'Content-Type': 'application/x-subrip'})
    deadline = time.monotonic() + 90
    while time.monotonic() < deadline:
        state = call(attempt)
        if state['state'] == 'COMPLETED':
            result = call(attempt + '/result')
            assert result['frameArtifacts'] and result['telemetry']['outcome'] == 'EXTRACTED_VALID'
            print(f"PASS CPU inference: {len(result['frameArtifacts'])} frames and valid GPS telemetry")
            return
        assert state['state'] in {'AWAITING_INPUT', 'QUEUED', 'RUNNING'}, state
        time.sleep(1)
    raise RuntimeError('AI did not complete the synthetic clip in time')


if __name__ == '__main__':
    if sys.argv[1] == 'api':
        smoke_api(json.loads(Path(sys.argv[2]).read_text()))
    else:
        smoke_ai(json.loads(sys.argv[2]))
