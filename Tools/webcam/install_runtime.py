"""Install only QEV-0.8B fast in a persistent per-user Python 3.12 environment."""
import argparse
from pathlib import Path
import shutil
import subprocess
import sys
import venv

APP_FILES = ('live.py', 'qev_backend.py', 'handset.py', 'desktop_capture.py', 'screen_study.py',
             'study_status.py', 'index.html', 'app.js', 'style.css')


def install_detector(destination):
    # Build / explicit installation only. The running game never downloads weights.
    import tempfile
    from urllib.request import urlopen
    from handset import FILENAME, verified
    path = destination / FILENAME
    if verified(path):
        return
    with tempfile.TemporaryDirectory(dir=destination) as tmp:
        staged = Path(tmp) / FILENAME
        with urlopen('https://download.pytorch.org/models/' + FILENAME, timeout=90) as response, staged.open('wb') as out:
            shutil.copyfileobj(response, out)
        if not verified(staged):
            raise ValueError('Phone detector download checksum mismatch')
        staged.replace(path)


def install_app(destination):
    source = Path(__file__).resolve().parent
    destination.mkdir(parents=True, exist_ok=True)
    if sys.platform == 'darwin':
        camera = destination / 'libstudy_camera.dylib'
        temporary = destination / 'libstudy_camera.building'
        try:
            subprocess.run(['xcrun', 'swiftc', '-O', '-emit-library', '-target', 'arm64-apple-macosx15.0',
                            str(source / 'study_camera.swift'), str(source / 'study_vision.swift'),
                            '-o', str(temporary)], check=True)
            temporary.replace(camera)
        finally:
            temporary.unlink(missing_ok=True)
        for name in ('study-window', 'study-status'):
            helper = destination / name
            temporary = helper.with_suffix('.building')
            try:
                subprocess.run(['xcrun', 'swiftc', '-O', '-target', 'arm64-apple-macosx15.0',
                                str(source / (name.replace('-', '_') + '.swift')), '-o', str(temporary)], check=True)
                temporary.replace(helper)
            finally:
                temporary.unlink(missing_ok=True)
    for name in APP_FILES:
        shutil.copy2(source / name, destination / name)
    install_detector(destination)

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--runtime-dir',type=Path,default=Path.home()/'.campuscommons'/'qev')
    parser.add_argument('--app-only', action='store_true', help='Refresh app files and the macOS helper without downloading the model')
    parser.add_argument('--app-dir', type=Path, help='Stage only client app files for an offline distribution build')
    args=parser.parse_args()
    if args.app_dir:
        install_app(args.app_dir)
        return
    if sys.version_info[:2] != (3,12):
        parser.error('Use Python 3.12')
    root=args.runtime_dir.expanduser().resolve();source=Path(__file__).resolve().parent
    if args.app_only:
        install_app(root / 'app')
        return
    venv.EnvBuilder(with_pip=True).create(root/'.venv')
    python=root/'.venv'/('Scripts/python.exe' if sys.platform=='win32' else 'bin/python')
    subprocess.run([str(python),'-m','pip','install','-r',str(source/'requirements-qev.txt')],check=True)
    install_app(root / 'app')
    subprocess.run([str(python),str(source/'setup_qev.py'),'--model-dir',str(root/'model'),
                    '--cache-dir',str(root/'hf-cache'/'hub')],check=True)
    print('QEV fast installed:',root)

if __name__=='__main__':main()
