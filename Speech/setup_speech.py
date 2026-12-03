"""Install this app's own pinned offline scorer. Does not record or run the app."""
from pathlib import Path
import os
import subprocess
import sys
import venv

REVISION = '8ede99219ebfb4bb0caa741a5752082a471431e1'
home = Path(os.environ['LOCALAPPDATA']) / 'FlashCardsSpeech'
python = home / 'venv/Scripts/python.exe'
if not python.exists():
    venv.EnvBuilder(with_pip=True).create(home / 'venv')
subprocess.run([str(python), '-m', 'pip', 'install',
    f'pronunciada[zh,ja] @ git+https://github.com/moglearn/pronunciada.git@{REVISION}'], check=True)
# Fetch/preprocess shared weights before the learner records anything.
subprocess.run([str(python), '-c',
    "from pronunciada.acoustic import build_union; build_union('zipa-small-crctc-500k', 'q4')"], check=True)
(home / 'ready').write_text(REVISION + '\nen de ja zh ko\n', encoding='ascii')
print('Offline speech ready: English, German, Japanese, Mandarin (both scripts), Korean.')
