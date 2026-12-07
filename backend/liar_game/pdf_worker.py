"""Isolate PDF decoding from the single game worker and its environment secrets."""
import contextlib
import io
import json
import sys

from fastapi import HTTPException, UploadFile
from . import app as game


if __name__ == '__main__':
    if sys.platform == 'linux':
        import resource
        resource.setrlimit(resource.RLIMIT_AS, (256 << 20, 256 << 20))
        resource.setrlimit(resource.RLIMIT_CPU, (18, 18))
    try:
        with contextlib.redirect_stdout(io.StringIO()):
            doc = game.upload(UploadFile(filename='study.pdf', file=sys.stdin.buffer), *map(int, sys.argv[1:]))
        session = game.get_session(doc['session_id'])
        json.dump([doc, session.pages, session.concept_labels], sys.stdout, ensure_ascii=False)
    except HTTPException as exc:
        json.dump([exc.status_code, exc.detail], sys.stdout)
