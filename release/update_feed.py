import base64
import hashlib
from pathlib import Path
import re
import subprocess
import zipfile


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def emit(payload, manifest, options):
    feed = options.update_feed
    if not feed and not options.update_key:
        return []
    if not feed or not options.update_key:
        raise ValueError('Specify both --update-feed and --update-key')
    if feed == 'local':
        if not options.test_id:
            raise ValueError('Local feeds require a disposable --test-id')
    elif not re.fullmatch(r'https://github\.com/[A-Za-z0-9_-]+/[A-Za-z0-9_-]+', feed):
        raise ValueError('Use the canonical GitHub repository URL')
    version = manifest['version']
    if manifest['online'].get('product') != version:
        raise ValueError('Build the Multiplayer client with -ProductVersion ' + version)
    key = options.update_key.resolve(strict=True)
    if any((path / '.git').exists() for path in key.parents) or any(
            key.is_relative_to(path.resolve()) for path in (options.output, options.workspace, options.native)):
        raise ValueError('Keep the signing key outside source and build directories')
    openssl = options.openssl
    result = subprocess.check_output([openssl, 'rsa', '-in', key, '-noout', '-modulus'], text=True).strip()
    if not re.fullmatch('Modulus=[A-F0-9]{768,1024}', result):
        raise ValueError('Use a 3072 or 4096 bit RSA signing key')
    modulus = bytes.fromhex(result.split('=')[1])
    if len(modulus) not in (384, 512):
        raise ValueError('Unsupported RSA key length')
    public = subprocess.check_output([openssl, 'pkey', '-in', key, '-pubout'])
    info = subprocess.check_output([openssl, 'rsa', '-pubin', '-text', '-noout'], input=public)
    if b'Exponent: 65537 ' not in info:
        raise ValueError('Use public exponent 65537')
    config = payload.parent / 'trust.txt'
    config.write_bytes(feed.encode('ascii') + b'\n' + base64.b64encode(modulus))
    archive = payload.parent / ('Vector-' + version + '.zip')
    with zipfile.ZipFile(archive, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=6) as target:
        for path in sorted(payload.rglob('*')):
            if path.is_file():
                target.write(path, path.relative_to(payload).as_posix())
    body = '\n'.join(['vector-stable-v1', version, str(archive.stat().st_size), digest(archive),
                      manifest['online']['build'], '1']).encode('ascii')
    signature = subprocess.check_output([openssl, 'dgst', '-sha256', '-sign', key], input=body)
    descriptor = payload.parent / 'update.v1'
    descriptor.write_bytes(base64.b64encode(signature) + b'\n' + body)
    return [archive.name, descriptor.name]