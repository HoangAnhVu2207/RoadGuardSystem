"""Private state for one explicitly owned, persistent local Mobile fixture."""
import base64
import json
import os
from pathlib import Path
import re
import secrets
import uuid


def initialize(root, catalog, environment):
    owner = environment['RG_SIGNED_OWNER']
    endpoint = environment['RG_SIGNED_STORAGE_PUBLIC']
    if not re.fullmatch('[0-9a-f]{32}', owner):
        raise ValueError('Invalid fixture owner')
    if not re.fullmatch(r'http://10\.0\.2\.2:[0-9]{1,5}', endpoint):
        raise ValueError('This profile supports the Android Emulator host alias only')
    port = int(endpoint.rsplit(':', 1)[1])
    if not 1024 <= port <= 65535:
        raise ValueError('Invalid storage port')
    root.mkdir(exist_ok=True)
    if (root / 'config.json').exists():
        existing = json.loads((root / 'config.json').read_text())
        if (existing['Handoff']['Owner'] != owner or
                existing['MinioStorage']['PublicEndpoint'] != endpoint or
                not all((root / n).is_file() for n in ['sql-password', 'storage.env', 'seed-credentials.json', 'accounts.private.json'])):
            raise ValueError('Existing private fixture state does not match; no overwrite')
        return
    if any(root.iterdir()):
        raise ValueError('Partial private fixture state; no regeneration')
    key = lambda: base64.b64encode(secrets.token_bytes(48)).decode('ascii')
    sql_password = 'Rg1!' + secrets.token_urlsafe(40)
    storage_password = secrets.token_urlsafe(48)
    actors = json.loads(catalog.read_text())['Actors']
    passwords = [{'ActorId': a['Id'], 'Password': 'Rg1!' + secrets.token_urlsafe(36)} for a in actors]
    config = {
        'Handoff': {'Enabled': True, 'Owner': owner, 'DataLabel': 'OWNED_SIGNED_MOBILE_FIXTURE',
                    'AllowedOrigins': ['http://localhost:5173', 'https://localhost:8744']},
        'Sandbox': {'Enabled': True, 'MailHost': 'mailpit', 'KeyPath': '/keys'},
        'RoadGuardDatabase': {'ConnectionString': f'Server=sql;Database=RoadGuard_FE_{owner};User ID=sa;Password={sql_password};Encrypt=true;TrustServerCertificate=true',
                              'InitializeOnStartup': False, 'SeedDevelopmentUsers': False},
        'Anh02': {'MockEnabled': False, 'WorkersEnabled': False},
        'AiRealWorker': {'Enabled': False},
        'Jwt': {'Issuer': 'roadguard-mobile-fixture', 'Audience': 'roadguard-mobile-fixture',
                'ActiveKeyId': 'fixture', 'SigningKeys': {'fixture': key()}, 'AccessTokenLifetimeMinutes': 15,
                'SessionLifetimeHours': 24, 'RefreshTokenLifetimeDays': 7},
        'PasswordChangeFingerprint': {'Key': key()},
        'IdentityOnboarding': {'Secret': key(), 'FrontendBaseUrl': 'http://localhost:5173'},
        'MinioStorage': {'Endpoint': 'http://minio:9000', 'PublicEndpoint': endpoint, 'AccessKey': 'signedfixture',
                         'SecretKey': storage_password, 'BucketName': 'roadguard-private', 'UseSsl': False},
        'Logging': {'LogLevel': {'Default': 'Warning', 'Microsoft': 'Warning'}}
    }
    files = {
        'sql-password': sql_password,
        'storage.env': f'MINIO_ROOT_USER=signedfixture\nMINIO_ROOT_PASSWORD={storage_password}\n',
        'seed-credentials.json': json.dumps({'BundleId': str(uuid.uuid4()), 'Passwords': passwords}),
        'accounts.private.json': json.dumps([{'id': a['Id'], 'key': a['Key'], 'email': a['Email'], 'role': a['Role'],
                                              'password': p['Password']} for a, p in zip(actors, passwords)], indent=2),
        'config.json': json.dumps(config, indent=2)
    }
    for name, content in files.items():
        path = root / name
        path.write_text(content, encoding='utf-8')
        path.chmod(0o444)


if __name__ == '__main__':
    initialize(Path('/state'), Path('/catalog/accounts.json'), os.environ)
    print('Owned local fixture private configuration ready; values omitted.')
