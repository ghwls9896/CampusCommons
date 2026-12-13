"""Private self-hosted inference. Deployment requires a verified free-credit window."""
from datetime import date, datetime, timezone
import os
import subprocess
import modal

MODEL = "gemma-4-E4B-it"
URL = ("https://huggingface.co/ggml-org/gemma-4-E4B-it-GGUF/resolve/"
       "8903cb408c7df39cde2ed15fac397e6d7be92951/gemma-4-E4B-it-Q4_0.gguf")
SHA = "a555b900214b477d8880e7832e0b8925e139b0159640036b09fe472b6f2097f2"
IMAGE = "ghcr.io/ggml-org/llama.cpp@sha256:17fc3f82732424c3c12f015838fdfa1ddf3b61340e11c15872a8685364362df8"
until = os.environ.get("LIAR_FREE_UNTIL", "")
today = datetime.now(timezone.utc).date()
if not until or not today <= date.fromisoformat(until) or not until.startswith(today.strftime("%Y-%m-")):
    raise RuntimeError("Verify current workspace credits and $0 spend limit before setting LIAR_FREE_UNTIL")

app = modal.App("study-liar-gemma")
image = (modal.Image.from_registry(IMAGE, add_python="3.12").entrypoint([])
         .run_commands(f"python -c \"import urllib.request; urllib.request.urlretrieve('{URL}', '/model.gguf')\"",
                       f"echo '{SHA}  /model.gguf' | sha256sum -c -")
         .env({"LIAR_FREE_UNTIL": until}))


@app.function(image=image, gpu="L4", min_containers=0, max_containers=1,
              scaledown_window=10, timeout=180)
@modal.web_server(8080, startup_timeout=95, requires_proxy_auth=True)
def inference():
    subprocess.Popen(["/app/llama-server", "-m", "/model.gguf", "--alias", MODEL,
                      "--host", "0.0.0.0", "--port", "8080", "-ngl", "99",
                      "-c", "8192", "-np", "1", "--reasoning", "off", "--no-webui",
                      "--log-disable"])
