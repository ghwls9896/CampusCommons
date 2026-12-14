import importlib.util
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))


class QEVContractTests(unittest.TestCase):
    def backend(self):
        self.assertIsNotNone(importlib.util.find_spec('qev_backend'), 'QEV backend is missing')
        import qev_backend
        return qev_backend

    def test_request_includes_drowsiness_as_the_fifth_activity_choice(self):
        request = self.backend().build_request()
        self.assertEqual(set(request['questions']), {'activity'})
        question = request['questions']['activity']
        self.assertEqual(question['type'], 'choice')
        self.assertEqual(set(question['criteria']), {'studying', 'phone', 'other', 'away', 'drowsy'})

    def test_scores_are_checked_before_an_activity_is_accepted(self):
        backend = self.backend()
        answer = {'choice': 'phone', 'probabilities': {
            'studying': .1, 'phone': .7, 'other': .1, 'away': .05, 'drowsy': .05}}
        self.assertEqual(backend.validate_answer(answer)['state'], 'phone')
        for change in ({'choice': 'unknown'}, {'choice': 'away'},
                       {'probabilities': {'phone': 1.}},
                       {'probabilities': {'studying': float('nan'), 'phone': .7, 'other': .1, 'away': .1, 'drowsy': .1}},
                       {'probabilities': {'studying': -.1, 'phone': .8, 'other': .1, 'away': .1, 'drowsy': .1}}):
            with self.subTest(change=change), self.assertRaises(ValueError):
                backend.validate_answer({**answer, **change})

    def test_handset_check_refines_an_ambiguous_pose_without_changing_score_total(self):
        from unittest.mock import Mock
        backend = self.backend().QEVBackend.__new__(self.backend().QEVBackend)
        backend.classify_with = Mock(side_effect=[
            dict(state='other', seconds=.5, probabilities=dict(paper=.1, screen=.1, phone=.2, other=.5, drowsy=.05, away=.05)),
            dict(seconds=.4, probabilities=dict(handset=.9, unused=.1))])
        result = backend.classify_pose(b'fixture')
        self.assertEqual(result['state'], 'phone')
        self.assertAlmostEqual(sum(result['probabilities'].values()), 1)
        self.assertAlmostEqual(result['probabilities']['phone'], .9)

    def test_looking_down_at_keyboard_needs_visible_handset_even_for_high_phone_scores(self):
        from unittest.mock import Mock, patch
        module = self.backend()
        for score in (.52, .89, 1.0):
            with self.subTest(score=score), patch.object(module, 'camera_evidence', return_value={'person': True}):
                backend = module.QEVBackend.__new__(module.QEVBackend)
                backend.classify_with = Mock(side_effect=[
                    dict(state='phone', seconds=.1, probabilities=dict(phone=score, screen=1-score,
                         paper=0, away=0, drowsy=0, other=0)),
                    dict(seconds=.1, probabilities=dict(handset=.42, unused=.58))])
                result = backend.classify_pose(b'fixture')
                self.assertEqual(result['state'], 'screen')
                self.assertEqual(result['probabilities']['phone'], 0)
                self.assertAlmostEqual(sum(result['probabilities'].values()), 1)
                from screen_study import combine
                self.assertFalse(combine(result['probabilities'], 'unknown')['observed'])

    def test_seat_guess_alone_cannot_turn_keyboard_use_into_a_phone(self):
        from unittest.mock import Mock, patch
        module = self.backend()
        backend = module.QEVBackend.__new__(module.QEVBackend)
        backend.classify_with = Mock(side_effect=[
            dict(state='screen', seconds=.1, probabilities=dict(phone=.02, screen=.76, paper=0, away=.2, drowsy=0, other=.02)),
            dict(seconds=.1, probabilities=dict(empty=.03, handset=.66, rest=.01, occupied=.3)),
            dict(seconds=.1, probabilities=dict(handset=.02, unused=.98))])
        with patch.object(module, 'camera_evidence', return_value={'person': False}):
            self.assertEqual(backend.classify_pose(b'fixture')['state'], 'screen')

    def test_held_phone_precedes_the_desk_pose_even_when_the_face_is_hidden(self):
        from unittest.mock import Mock, patch
        module = self.backend()
        backend = module.QEVBackend.__new__(module.QEVBackend)
        backend.mode = 'fast'
        backend.classify_with = Mock(return_value=dict(state='handset', seconds=.12,
            probabilities=dict(handset=.92, unused=.08)))
        with patch.object(module, 'camera_evidence', return_value=dict(person=True, hand=True)):
            result = backend.classify_pose(b'fixture')
        self.assertIs(backend.classify_with.call_args.args[1], module.HANDSET_CRITERIA)
        self.assertEqual(backend.classify_with.call_count, 1)
        self.assertEqual(result['state'], 'phone')
        self.assertTrue(result['camera_confirmed'])
        self.assertAlmostEqual(sum(result['probabilities'].values()), 1)

    def test_keyboard_hand_does_not_authorize_phone_and_check_is_not_repeated(self):
        from unittest.mock import Mock, patch
        module = self.backend()
        backend = module.QEVBackend.__new__(module.QEVBackend)
        backend.mode = 'fast'
        backend.classify_with = Mock(side_effect=[
            dict(state='unused', seconds=.1, probabilities=dict(handset=.08, unused=.92)),
            dict(state='phone', seconds=.2, probabilities=dict(paper=0, phone=.81, screen=.19, other=0, drowsy=0, away=0))])
        with patch.object(module, 'camera_evidence', return_value=dict(person=True, hand=True)):
            result = backend.classify_pose(b'fixture')
        self.assertEqual(result['state'], 'screen')
        self.assertFalse(result.get('camera_confirmed'))
        self.assertEqual(backend.classify_with.call_count, 2)

    def test_empty_foreground_preempts_sleep_and_does_not_need_a_screen(self):
        from unittest.mock import Mock, patch
        from screen_study import combine
        from PIL import Image
        from io import BytesIO
        module = self.backend()
        backend = module.QEVBackend.__new__(module.QEVBackend)
        backend.mode = 'fast'
        backend.classify_with = Mock(side_effect=AssertionError("no slow model on an empty seat"))
        with Image.new('RGB', (64, 64), '#998877') as image, BytesIO() as data:
            image.paste('#524432', (0, 0, 32, 64))
            image.save(data, format='JPEG')
            with patch.object(module, 'camera_evidence', return_value=dict(person=False, empty=True)):
                result = backend.classify_pose(data.getvalue())
            self.assertEqual(combine(result['probabilities'], 'unknown')['state'], 'away')
            self.assertTrue(result['camera_confirmed'])

    def test_small_phone_over_a_book_gets_a_separate_hand_crop(self):
        from unittest.mock import Mock, patch
        from PIL import Image
        from io import BytesIO
        module = self.backend()
        backend = module.QEVBackend.__new__(module.QEVBackend)
        backend.mode = 'fast'
        backend.classify_with = Mock(side_effect=[
            dict(state='unused', seconds=.1, probabilities=dict(handset=.16, unused=.84)),
            dict(state='paper', seconds=.2, probabilities=dict(paper=.51, phone=.18, screen=.15, other=.1, drowsy=.06, away=0)),
            dict(state='handset', seconds=.1, probabilities=dict(handset=.9, unused=.1))])
        with Image.new('RGB', (256, 144), '#998877') as image, BytesIO() as data:
            image.paste('#524432', (0, 0, 128, 144))
            image.save(data, format='JPEG')
            hints = dict(person=True, hand=True, hand_center=(.5, .5))
            with patch.object(module, 'camera_evidence', return_value=hints):
                result = backend.classify_pose(data.getvalue())
            self.assertEqual(result['state'], 'phone')
            self.assertTrue(result['camera_confirmed'])
            with Image.open(BytesIO(backend.classify_with.call_args.args[0])) as crop:
                self.assertLess(crop.width, image.width)

    def test_handset_near_second_hand_is_checked_even_if_the_desk_looks_like_a_computer(self):
        from unittest.mock import Mock
        module = self.backend()
        backend = module.QEVBackend.__new__(module.QEVBackend)
        backend.mode = 'fast'
        backend.classify_with = Mock(side_effect=[
            dict(state='unused', seconds=.1, probabilities=dict(handset=.04, unused=.96)),
            dict(state='screen', seconds=.3, probabilities=dict(paper=.03, phone=.02, screen=.87, other=.08, drowsy=0, away=0))])
        backend.inspect_hand_region = Mock(side_effect=[
            dict(seconds=.1, probabilities=dict(handset=.08)), dict(seconds=.1, probabilities=dict(handset=.91))])
        result = backend.classify_pose(b'fixture', hints=dict(person=True, hand=True,
            hand_center=(.25, .6), hand_centers=[(.25, .6), (.7, .55)]))
        self.assertEqual(result['state'], 'phone')
        self.assertTrue(result['camera_confirmed'])

    def test_detection_requires_a_hand_near_the_phone_not_a_phone_on_the_desk(self):
        from handset import match_phone
        phone = (.90, (.41, .32, .50, .65))
        self.assertTrue(match_phone([phone], [(.52, .62)])[0])
        self.assertFalse(match_phone([phone], [(.12, .81)])[0])
        self.assertFalse(match_phone([phone], [])[0])
        self.assertFalse(match_phone([(.9, (.38, .8, .61, .85))], [(.4, .8)])[0])

    def test_detected_device_by_fingers_does_not_wait_for_a_pose_decision(self):
        from unittest.mock import Mock, patch
        from PIL import Image
        from io import BytesIO
        module = self.backend()
        backend = module.QEVBackend.__new__(module.QEVBackend)
        backend.mode = 'fast'
        backend.phone_detector = Mock(return_value=[(.85, (.43, .3, .52, .59))])
        hints = dict(person=True, hand=True, hand_centers=[(.51, .6)])
        with Image.new('RGB', (256, 144), '#998877') as image, BytesIO() as data:
            image.paste('#524432', (0, 0, 128, 144))
            image.save(data, format='JPEG')
            with patch.object(module, 'camera_evidence', return_value=hints):
                _, decision = backend.camera_precheck(data.getvalue())
            self.assertEqual(decision['state'], 'phone')
            self.assertTrue(decision['camera_confirmed'])

    def test_wide_webcam_rechecks_center_before_declaring_away(self):
        from unittest.mock import Mock, patch
        from PIL import Image
        from io import BytesIO
        module = self.backend()
        backend = module.QEVBackend.__new__(module.QEVBackend)
        backend.mode = 'fast'
        backend.phone_detector = Mock(return_value=[])
        with Image.new('RGB', (960,540), '#998877') as image, BytesIO() as frame:
            image.paste('#524432', (0, 0, 480, 540))
            image.save(frame, format='JPEG')
            with patch.object(module, 'camera_evidence', side_effect=[
                    dict(person=False, hand=False, empty=True),
                    dict(person=True, hand=True, hand_centers=[(.7, .62)], eyesOpen=True)]):
                hints, decision = backend.camera_precheck(frame.getvalue())
        self.assertIsNone(decision)
        self.assertTrue(hints['person'] and hints['hand'])
        self.assertAlmostEqual(hints['hand_centers'][0][0], .6125)

    def test_covered_camera_cannot_claim_empty_seat(self):
        from unittest.mock import Mock, patch
        from PIL import Image
        from io import BytesIO
        module = self.backend()
        backend = module.QEVBackend.__new__(module.QEVBackend)
        backend.mode = 'fast'
        backend.classify_with = Mock(side_effect=AssertionError("covered lens"))
        with Image.new('RGB', (64, 64), 'black') as image, BytesIO() as data:
            image.save(data, format='JPEG')
            with patch.object(module, 'camera_evidence', return_value=dict(person=False, empty=True)):
                self.assertFalse(backend.classify_pose(data.getvalue())['observed'])

    def test_uncertain_empty_seat_uses_foreground_occupancy(self):
        from unittest.mock import Mock
        backend = self.backend().QEVBackend.__new__(self.backend().QEVBackend)
        backend.classify_with = Mock(side_effect=[
            dict(state='away', seconds=.4, probabilities=dict(paper=.1, screen=.15, phone=.05, other=.15, drowsy=.15, away=.4)),
            dict(seconds=.2, probabilities=dict(empty=.86, occupied=.10, rest=.02, handset=.02))])
        result = backend.classify_pose(b'fixture')
        self.assertEqual(result['state'], 'away')
        self.assertAlmostEqual(result['confidence'], .86)
        self.assertAlmostEqual(sum(result['probabilities'].values()), 1)

    def test_sleep_requires_presence_and_confirmed_rest(self):
        from unittest.mock import Mock, patch
        from screen_study import combine
        module = self.backend()
        backend = module.QEVBackend.__new__(module.QEVBackend)
        initial = dict(paper=.04, screen=.08, phone=.01, other=.02, drowsy=.83, away=.02)
        for present, eyes, check, expected in [
                (False, False, dict(empty=.89, occupied=.05, rest=.05, handset=.01), 'away'),
                (True, True, dict(rest=.91, reading=.03, awake=.06), 'screen'),
                (True, False, dict(rest=.52, reading=.20, awake=.28), 'screen'),
                (True, False, dict(rest=.88, reading=.04, awake=.08), 'drowsy')]:
            with self.subTest(expected=expected), patch.object(module, 'camera_evidence',
                    return_value=dict(person=present, eyesOpen=eyes)):
                backend.classify_with = Mock(side_effect=[
                    dict(state='drowsy', seconds=.4, probabilities=initial),
                    dict(seconds=.2, probabilities=check)])
                result = backend.classify_pose(b'fixture')
                self.assertEqual(result['state'], expected)
                self.assertAlmostEqual(sum(result['probabilities'].values()), 1)
                if expected == 'screen':
                    scores = result['probabilities']
                    self.assertFalse(combine(scores, 'unknown')['observed'])
                    self.assertEqual(combine(scores, 'study')['state'], 'studying')
                    self.assertEqual(combine(scores, 'other')['state'], 'other')

    def test_hidden_face_does_not_override_handset_or_rest(self):
        from unittest.mock import Mock, patch
        module = self.backend()
        backend = module.QEVBackend.__new__(module.QEVBackend)
        for state in ('phone', 'drowsy'):
            scores = dict(away=.2, paper=.02, screen=.02, other=.02, phone=.02, drowsy=.02)
            scores[state] += .70
            replies = [
                dict(state=state, seconds=.2, probabilities=scores),
                dict(seconds=.2, probabilities=dict(empty=.49, handset=.2, rest=.2, occupied=.11)),
                dict(seconds=.2, probabilities=(dict(handset=.94, unused=.06) if state == 'phone'
                                              else dict(reading=.02, rest=.92, awake=.06)))]
            with patch.object(module, 'camera_evidence', return_value=dict(person=False)):
                backend.classify_with = Mock(side_effect=replies)
                self.assertEqual(backend.classify_pose(b'fixture')['state'], state)

    def test_drowsy_result_is_accepted_without_a_sixth_unknown_category(self):
        result = self.backend().validate_answer({'choice': 'other', 'abstained': True, 'probabilities': {
            'studying': .19, 'phone': .19, 'other': .24, 'away': .19, 'drowsy': .19}})
        self.assertEqual(result['state'], 'other')
        result = self.backend().validate_answer({'choice': 'drowsy', 'probabilities': {
            'studying': .1, 'phone': .05, 'other': .1, 'away': .05, 'drowsy': .7}})
        self.assertEqual(result['state'], 'drowsy')
        with self.assertRaises(ValueError):
            self.backend().validate_answer({'choice': 'studying', 'probabilities': {
                'studying': .7, 'phone': .1, 'other': .1, 'away': .1}})


if __name__ == '__main__':
    unittest.main()
