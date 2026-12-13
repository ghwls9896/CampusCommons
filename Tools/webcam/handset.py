"""Local COCO phone proposals. Frames and detections are never written to disk."""
from hashlib import sha256
from pathlib import Path

FILENAME = 'fasterrcnn_mobilenet_v3_large_fpn-fb6a3cc7.pth'
DIGEST = 'fb6a3cc702b1df54c18a44b26708cd083614211062d0c36d2ca7bf9270df3533'


def verified(path):
    if not path.is_file():
        return False
    digest = sha256()
    with path.open('rb') as f:
        for block in iter(lambda: f.read(1 << 20), b''):
            digest.update(block)
    return digest.hexdigest() == DIGEST


def match_phone(boxes, hands, aspect=1.):
    """Return an upright phone held near fingers, or a site for a second visual check."""
    candidate = None
    for score, (left, top, right, bottom) in boxes:
        w, h = right - left, bottom - top
        if score < .22 or min(w, h) < .022 or max(w, h) > .8:
            continue
        center = ((left + right) / 2, (top + bottom) / 2)
        near = any(left - .08 <= x <= right + .08 and top - .045 <= y <= bottom + .115
                   for x, y in hands)
        if near and score >= .58 and h > w * aspect * 1.1 and center[1] < .87:
            return True, center
        if candidate is None and (near or (score >= .42 and center[1] < .81)):
            candidate = center
    return False, candidate


def load(directory):
    weights = Path(directory) / FILENAME
    if not weights.is_file():  # An older editor install still has the vision-language fallback.
        return None
    if not verified(weights):
        raise ValueError('Phone detector checksum mismatch')
    import torch
    from torchvision.models.detection import fasterrcnn_mobilenet_v3_large_fpn
    from torchvision.transforms.functional import pil_to_tensor
    detector = fasterrcnn_mobilenet_v3_large_fpn(
        weights=None, weights_backbone=None, min_size=384, max_size=640,
        box_score_thresh=.21, box_detections_per_img=30, rpn_post_nms_top_n_test=150)
    detector.load_state_dict(torch.load(weights, weights_only=True, map_location='cpu'))
    detector.eval()

    @torch.inference_mode()
    def locate(image):
        with image.convert('RGB') as rgb:
            pixels = pil_to_tensor(rgb).float().div_(255.)
        result = detector([pixels])[0]
        phones = result['labels'] == 77  # TorchVision COCO cell phone
        bounds = result['boxes'][phones] / torch.tensor([*image.size, *image.size])
        return list(zip(result['scores'][phones].tolist(), bounds.tolist()))
    return locate
