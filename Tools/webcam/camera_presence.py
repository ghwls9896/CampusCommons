"""Local CPU person detector used to route webcam frames. Weights are installed at setup."""
from hashlib import sha256
from pathlib import Path
from tempfile import NamedTemporaryFile
from urllib.request import urlopen

WEIGHTS = 'ssdlite320_mobilenet_v3_large_coco-a79551df.pth'
CHECKSUM = 'a79551df90c79834bcd3bb3845ef9d966b5449a3a9b2833ae8404778ca5d65d2'


def install_weights(directory):
    directory = Path(directory)
    directory.mkdir(exist_ok=True, parents=True)
    target = directory / WEIGHTS
    if target.is_file() and sha256(target.read_bytes()).hexdigest() == CHECKSUM:
        return
    with NamedTemporaryFile(dir=directory, delete=False) as file:
        temporary = Path(file.name)
    try:
        with urlopen('https://download.pytorch.org/models/' + WEIGHTS, timeout=60) as source:
            data = source.read(15 * 1024 * 1024)
        if sha256(data).hexdigest() != CHECKSUM:
            raise ValueError('Unexpected torchvision person detector checksum')
        temporary.write_bytes(data)
        temporary.replace(target)
    finally:
        temporary.unlink(missing_ok=True)


def load_person_detector(directory):
    import torch
    from torchvision.models.detection import ssdlite320_mobilenet_v3_large
    from torchvision.transforms.functional import to_tensor

    path = Path(directory) / WEIGHTS
    if not path.is_file():
        return None  # Older installations can use the visual occupancy question offline.
    if sha256(path.read_bytes()).hexdigest() != CHECKSUM:
        raise ValueError('Invalid person detector weights')
    model = ssdlite320_mobilenet_v3_large(weights=None, weights_backbone=None)
    model.load_state_dict(torch.load(path, map_location='cpu', weights_only=True))
    model.eval()

    @torch.inference_mode()
    def person_visible(image):
        detection = model([to_tensor(image)])[0]
        # COCO label 1 includes people even if their face is turned away or covered.
        boxes = detection['boxes']
        area = (boxes[:, 2] - boxes[:, 0]) * (boxes[:, 3] - boxes[:, 1])
        foreground = area >= .05 * image.width * image.height
        return bool(((detection['labels'] == 1) & (detection['scores'] >= .75) & foreground).any())

    return person_visible
