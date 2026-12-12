"""Offline acceptance checks on generated monitor images. No desktop or camera access."""
from io import BytesIO
import os
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))


def lecture(draw, left, width):
    from PIL import ImageFont
    draw.rectangle((left, 0, left + width - 1, 719), fill='#f6f6ee')
    for row, (size, line) in enumerate([
        (24, 'MATHEMATICS   /   LECTURE 04'),
        (40, 'Derivatives and slopes'),
        (28, 'Definition of a derivative'),
        (24, "f'(x) = lim [f(x+h) - f(x)] / h"),
        (24, 'Example. For f(x) = x squared,'),
        (24, "the slope is f'(x) = 2x."),
        (24, 'Practice: Find the slope at x = 3.')]):
        draw.text((left + 26, 38 + row * 72), line, fill='#183347', font=ImageFont.load_default(size=size))
    draw.line([(left+70, 660), (left+70, 555), (left+70, 660), (left+360, 660)], fill='black', width=3)
    draw.line([(left+80+x, 655-x*x/900) for x in range(280)], fill='#186b61', width=4)


def arcade(draw, left, width):
    from PIL import ImageFont
    draw.rectangle((left, 0, left + width - 1, 719), fill='#141030')
    for y in range(5):
        for x in range(6):
            cx, cy = left + 60 + x * (width - 95) // 6, 170 + 45 * y
            draw.rectangle((cx-12, cy, cx+12, cy+14), fill='#52d9bc')
            draw.rectangle((cx-6, cy+4, cx-2, cy+8), fill='black')
            draw.rectangle((cx+2, cy+4, cx+6, cy+8), fill='black')
    for y, line, size in [(35, 'SPACE INVADERS', 40), (92, 'SCORE  09500     LIVES  3', 24),
                          (480, 'GAME OVER', 54), (600, 'PLAY AGAIN', 26)]:
        draw.text((left+35, y), line, fill='white', font=ImageFont.load_default(size=size))


def paper(draw, left, width):
    from PIL import ImageFont
    draw.rectangle((0,0,1279,719),fill='#42454b')
    draw.rectangle((190,0,1080,719),fill='white')
    for i, line in enumerate(('Journal of Mathematics', 'Estimating the slope of a curve',
            'Abstract', 'We study how local polynomial methods estimate derivatives.',
            'Methods', 'The experiment compares the estimator on smooth curves.',
            'Results', 'Error decreases as the sampling density increases.',
            'References', '1. Introduction to numerical analysis.')):
        draw.text((235,38+i*62), line, font=ImageFont.load_default(size=27 if i<3 else 23), fill='#202020')


def video(draw, left, width):
    from PIL import ImageFont
    arcade(draw, left, width)
    draw.rectangle((0,0,1279,66),fill='#181818')
    draw.text((28,12), 'YouTube', font=ImageFont.load_default(size=32), fill='white')
    draw.rectangle((0,629,1279,719),fill='#181818')
    draw.line((20,641,1240,641),fill='#ff3030',width=4)
    draw.text((28,658), 'Space Invaders gameplay highlights   |   Arcade channel',font=ImageFont.load_default(size=24),fill='white')


@unittest.skipUnless(os.environ.get('QEV_MONITOR_RUNTIME'), 'opt-in offline QEV monitor test')
class MonitorModelTests(unittest.TestCase):
    def test_entire_monitor_lecture_game_and_split_view(self):
        from PIL import Image, ImageDraw
        from qev_backend import QEVBackend
        root = Path(os.environ['QEV_MONITOR_RUNTIME'])
        model = QEVBackend.load(root/'model', root/'hf-cache/hub')
        for panes, expected in [((lecture,), 'study'), ((arcade,), 'other'),
                                ((lecture, arcade), 'unknown'), ((arcade, lecture), 'unknown'), ((paper,), 'study'), ((video,), 'other')]:
            with self.subTest(panes=[p.__name__ for p in panes]), Image.new('RGB', (1280, 720)) as image:
                width = image.width // len(panes)
                for i, paint in enumerate(panes):
                    paint(ImageDraw.Draw(image), i * width, width)
                with BytesIO() as buffer:
                    image.save(buffer, format='JPEG', quality=85)
                    title, words = '', ''
                    if panes == (paper,):
                        title, words = 'Numerical analysis.pdf', 'Abstract Methods Results References'
                    if panes == (video,):
                        title, words = 'Space Invaders gameplay highlights - YouTube', 'Space Invaders GAME OVER'
                    self.assertEqual(model.classify_screen(buffer.getvalue(), title=title, words=words), expected)

    def test_same_frame_rechecks_preserve_native_scores(self):
        from PIL import Image, ImageDraw
        from qev_backend import QEVBackend, CAMERA_CRITERIA, POSTURE_CRITERIA, HANDSET_CRITERIA
        root = Path(os.environ['QEV_MONITOR_RUNTIME'])
        model = QEVBackend.load(root/'model', root/'hf-cache/hub')
        with Image.new('RGB', (512, 288), '#cbbda4') as image, BytesIO() as buffer:
            ImageDraw.Draw(image).rectangle((120, 36, 350, 240), fill='#313a48')
            image.save(buffer, format='JPEG')
            data = buffer.getvalue()
        features = []
        for criteria in (CAMERA_CRITERIA, HANDSET_CRITERIA, POSTURE_CRITERIA):
            native = model.classify_with(data, criteria, 'Camera verification frame')
            reused = model.classify_with(data, criteria, 'Camera verification frame', frame_features=features)
            self.assertEqual(native['state'], reused['state'])
            for label, probability in native['probabilities'].items():
                self.assertAlmostEqual(probability, reused['probabilities'][label], places=5)
        self.assertEqual(len(features), 1)
